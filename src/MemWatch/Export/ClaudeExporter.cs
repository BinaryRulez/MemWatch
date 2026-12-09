using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MemWatch.Monitoring;
using MemWatch.UI;
using MemWatch.Util;

namespace MemWatch.Export
{
    /// <summary>Builds MemWatch-export-*.zip on the Desktop: data, system facts and instructions for Claude.</summary>
    internal static class ClaudeExporter
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string Export(Store store)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
            var name = "MemWatch-export-" + stamp;
            var tmp = Path.Combine(Path.GetTempPath(), name);
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                var dataDir = Path.Combine(tmp, "data");
                var minDir = Path.Combine(dataDir, "minute");
                Directory.CreateDirectory(minDir);

                store.FlushBucket();
                var cutDay = DateTime.Now.AddDays(-Store.ExportDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var f in Directory.GetFiles(AppInfo.MinuteDir, "*.jsonl"))
                    if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), cutDay) >= 0)
                        File.Copy(f, Path.Combine(minDir, Path.GetFileName(f)));
                foreach (var f in new[] { store.AggFile, store.EventsFile, AppInfo.LogFile, store.PoolTagsFile, Advanced.PagesFile, Advanced.StatusFile, TagResolver.MapFile, MiniFilters.FilePath, PoolTrace.ResultFile })
                    if (File.Exists(f)) File.Copy(f, Path.Combine(dataDir, Path.GetFileName(f)));

                Dashboard.WriteFiles(store, Path.Combine(tmp, "dashboard"));

                var info = SystemInfo.Build(true);
                File.WriteAllText(Path.Combine(tmp, "system.json"), Json.Serialize(info), Utf8);

                var csv = new StringBuilder("Name;PID;PrivateRAM_MB;Commit_MB;WorkingSet_MB;Handles;Threads\r\n");
                foreach (var row in Collector.ProcessTable()) csv.Append(string.Join(";", row)).Append("\r\n");
                File.WriteAllText(Path.Combine(tmp, "processes.csv"), csv.ToString(), new UTF8Encoding(true));

                File.WriteAllText(Path.Combine(tmp, "README-FOR-CLAUDE.md"), BuildReadme(store, info), Utf8);

                var zip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name + ".zip");
                if (File.Exists(zip)) File.Delete(zip);
                ZipFile.CreateFromDirectory(tmp, zip, CompressionLevel.Optimal, false);
                store.AddAppEvent("export", Path.GetFileName(zip));
                return zip;
            }
            finally
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            }
        }

        // ------------------------------------------------------------------ README-FOR-CLAUDE.md
        private static string BuildReadme(Store store, Dictionary<string, object> info)
        {
            var fr = L.Lang == "fr";
            var sb = new StringBuilder();
            var tag = "v" + AppInfo.VersionText;
            sb.AppendLine("# MemWatch export").AppendLine();
            sb.AppendLine((fr ? "Généré le " : "Generated on ") + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                          " · MemWatch " + AppInfo.VersionText + " · `" + Environment.MachineName + "`").AppendLine();

            if (fr)
            {
                sb.AppendLine("## Ce que je te demande, Claude").AppendLine();
                sb.AppendLine("1. **Analyse les données** : qu'est-ce qui consomme la mémoire au fil du temps, qu'est-ce qui grossit, est-ce que ça repart à zéro au redémarrage, à l'arrêt (démarrage rapide) ou à la fermeture de session ? Donne tes hypothèses avec un niveau de confiance et des recommandations concrètes.");
                sb.AppendLine("2. **Améliore MemWatch sur tous ses aspects** (collecte, analyses, tableau de bord, installation, performances, robustesse). Le code source de cette version est ici : " + AppInfo.RepoUrl + "/tree/" + tag + " (format des données : `docs/DATA-FORMAT.md`).");
                sb.AppendLine("3. Propose les modifications sous forme de fichiers complets ou de pull request, en gardant la compatibilité .NET Framework 4.8 et les deux langues (anglais et français).").AppendLine();
                sb.AppendLine("Si le tableau de bord a produit un fichier `memwatch-analysis-*.md` (bouton « Télécharger l'analyse »), il est joint aussi.").AppendLine();
            }
            else
            {
                sb.AppendLine("## What I'm asking you, Claude").AppendLine();
                sb.AppendLine("1. **Analyse the data**: what uses memory over time, what keeps growing, and does it reset on restart, on shutdown (fast startup) or on sign-out? Give hypotheses with a confidence level and concrete recommendations.");
                sb.AppendLine("2. **Improve MemWatch in every respect** (collection, analyses, dashboard, installation, performance, robustness). The source code of this version is at " + AppInfo.RepoUrl + "/tree/" + tag + " (data format: `docs/DATA-FORMAT.md`).");
                sb.AppendLine("3. Propose changes as complete files or a pull request, keeping .NET Framework 4.8 compatibility and both languages (English and French).").AppendLine();
                sb.AppendLine("If the dashboard produced a `memwatch-analysis-*.md` file (\"Download analysis\" button), it is attached too.").AppendLine();
            }

            sb.AppendLine(fr ? "## Résumé par session noyau (entre deux démarrages à froid)" : "## Summary per kernel session (between two cold boots)").AppendLine();
            sb.AppendLine(SessionTable(store, fr)).AppendLine();

            sb.AppendLine(fr ? "## Système" : "## System").AppendLine();
            sb.AppendLine("- " + Get(info, "os") + " (build " + Get(info, "build") + "), " + Get(info, "manufacturer") + " " + Get(info, "model"));
            sb.AppendLine("- CPU: " + Get(info, "cpu") + " · RAM: " + Get(info, "ramVisibleMB") + " MB visible");
            sb.AppendLine("- Fast startup: " + Get(info, "fastStartup") + " · Hibernation: " + Get(info, "hibernation") + " · VBS: " + Get(info, "vbs") + " · Hyper-V: " + Get(info, "hyperV"));
            if (info.TryGetValue("gpus", out var g) && g is IEnumerable<Dictionary<string, object>> gpus)
                foreach (var gpu in gpus) sb.AppendLine("- GPU: " + Get(gpu, "name") + " (driver " + Get(gpu, "driver") + ", " + Get(gpu, "driverDate") + ")");
            sb.AppendLine().AppendLine(fr
                ? "Détail complet (barrettes, fichier d'échange, pilotes tiers avec versions, pilotes noyau actifs) : `system.json`."
                : "Full details (memory modules, page file, third-party drivers with versions, running kernel drivers): `system.json`.").AppendLine();

            sb.AppendLine(fr ? "## Contenu de l'archive" : "## Archive contents").AppendLine();
            sb.AppendLine("| Path | " + (fr ? "Contenu" : "Contents") + " |").AppendLine("|---|---|");
            sb.AppendLine("| `system.json` | " + (fr ? "configuration matérielle et logicielle, pilotes" : "hardware and software configuration, drivers") + " |");
            sb.AppendLine("| `processes.csv` | " + (fr ? "tous les processus au moment de l'export (Mo)" : "every process at export time (MB)") + " |");
            sb.AppendLine("| `data/minute/*.jsonl` | " + (fr ? "un relevé par minute, " + Store.ExportDays + " derniers jours" : "one reading per minute, last " + Store.ExportDays + " days") + " |");
            sb.AppendLine("| `data/agg15.jsonl` | " + (fr ? "moyennes par 15 min, jusqu'à " + Store.RetentionDays + " jours" : "15-minute averages, up to " + Store.RetentionDays + " days") + " |");
            sb.AppendLine("| `data/events.jsonl` | " + (fr ? "démarrages, arrêts, sessions, veilles" : "boots, shutdowns, sessions, sleep") + " |");
            sb.AppendLine("| `data/pooltags.jsonl` | " + (fr ? "tags du pool noyau (type PoolMon), toutes les 15 min" : "kernel pool tags (PoolMon-style), every 15 min") + " |");
            sb.AppendLine("| `data/tagmap.json` | " + (fr ? "pilotes qui contiennent chaque tag suivi" : "drivers that contain each tracked tag") + " |");
            sb.AppendLine("| `data/minifilters.json` | " + (fr ? "filtres de fichiers chargés (fltmc filters) avec leur éditeur, si mesures avancées" : "loaded file-system filters (fltmc filters) with their publisher, with advanced measurements") + " |");
            sb.AppendLine("| `data/pooltrace.json` | " + (fr ? "trace des allocations du tag qui grossit avec leurs piles d'appels : pilote pour le compte duquel la mémoire non libérée a été allouée" : "trace of the growing tag's allocations with call stacks: driver on whose behalf the memory not given back was allocated") + " |");
            sb.AppendLine("| `data/pages.jsonl` | " + (fr ? "répartition page par page de la RAM (mesures avancées, si activées)" : "page-by-page RAM breakdown (advanced measurements, if enabled)") + " |");
            sb.AppendLine("| `data/memwatch.log` | " + (fr ? "erreurs de MemWatch" : "MemWatch errors") + " |");
            sb.AppendLine("| `dashboard/dashboard.html` | " + (fr ? "le tableau de bord avec un instantané des données" : "the dashboard with a snapshot of the data") + " |").AppendLine();

            sb.AppendLine(fr ? "## Limites connues" : "## Known limitations").AppendLine();
            sb.AppendLine(fr
                ? "- Sans les mesures avancées (menu, droits admin), tables de pages, mémoire verrouillée par les pilotes et mémoire cédée à l'hyperviseur restent regroupées dans `na` (non attribuée). Avec, `pages.jsonl` les sépare toutes les 15 min."
                : "- Without advanced measurements (menu, admin rights), page tables, driver-locked memory and memory given to the hypervisor stay together in `na` (unattributed). With them, `pages.jsonl` separates them every 15 minutes.");
            sb.AppendLine(fr
                ? "- Le lien tag → pilote cherche la chaîne du tag dans les pilotes chargés (comme `findstr`) : plusieurs fichiers peuvent correspondre."
                : "- The tag → driver link searches the tag string in the loaded drivers (like `findstr`): several files can match.");
            sb.AppendLine(fr
                ? "- Seuls les ~30 plus gros noms de processus sont gardés par relevé ; aucun relevé quand la session est fermée."
                : "- Only the ~30 biggest process names are kept per reading; no readings while signed out.");
            return sb.ToString();
        }

        private static string Get(IDictionary<string, object> d, string k) => d != null && d.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "?";

        private static readonly Regex LineRx = new Regex(
            "^\\{\"t\":\"([^\"]+)\",\"bt\":\"([^\"]+)\".*?\"used\":([\\d.]+).*?\"np\":([\\d.]+).*?\"priv\":([\\d.]+).*?\"na\":([\\d.]+)", RegexOptions.Compiled);

        private static string SessionTable(Store store, bool fr)
        {
            var groups = new List<(string Boot, string First, string Last, double[] F, double[] Lst, double Max)>();
            foreach (var l in store.HistoryLines())
            {
                var m = LineRx.Match(l);
                if (!m.Success) continue;
                double P(int i) => double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
                var vals = new[] { P(3), P(5), P(6), P(4) }; // used, priv, na, np
                var bt = m.Groups[2].Value;
                var idx = groups.FindIndex(x => x.Boot == bt);
                if (idx < 0) groups.Add((bt, m.Groups[1].Value, m.Groups[1].Value, vals, vals, vals[0]));
                else { var x = groups[idx]; groups[idx] = (x.Boot, x.First, m.Groups[1].Value, x.F, vals, Math.Max(x.Max, vals[0])); }
            }
            var sb = new StringBuilder();
            sb.AppendLine(fr
                ? "| Noyau démarré le | Premier relevé | Dernier relevé | Utilisée (Mo) début → fin (max) | Processus (Mo) | Non attribuée (Mo) | Pool non paginé (Mo) |"
                : "| Kernel booted | First reading | Last reading | Used (MB) start → end (max) | Processes (MB) | Unattributed (MB) | Non-paged pool (MB) |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var x in groups)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3:0} → {4:0} ({5:0}) | {6:0} → {7:0} | {8:0} → {9:0} | {10:0} → {11:0} |",
                    x.Boot, x.First, x.Last, x.F[0], x.Lst[0], x.Max, x.F[1], x.Lst[1], x.F[2], x.Lst[2], x.F[3], x.Lst[3]));
            if (groups.Count == 0) sb.AppendLine(fr ? "| (pas encore de données) | | | | | | |" : "| (no data yet) | | | | | | |");
            return sb.ToString();
        }
    }
}
