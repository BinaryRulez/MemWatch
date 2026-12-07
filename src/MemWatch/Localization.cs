using System;
using System.Collections.Generic;
using System.Globalization;

namespace MemWatch
{
    /// <summary>English / French strings for the native UI. The dashboard has its own dictionary (Resources/dashboard.html).</summary>
    internal static class L
    {
        /// <summary>Effective language: "en" or "fr".</summary>
        public static string Lang { get; private set; } = "en";
        public static CultureInfo Culture => CultureInfo.GetCultureInfo(Lang == "fr" ? "fr-FR" : "en-US");

        public static void Apply(string setting)
        {
            if (setting == "fr" || setting == "en") Lang = setting;
            else Lang = string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "fr", StringComparison.OrdinalIgnoreCase) ? "fr" : "en";
        }

        public static string T(string key, params object[] args)
        {
            var table = Lang == "fr" ? Fr : En;
            if (!table.TryGetValue(key, out var s) && !En.TryGetValue(key, out s)) s = key;
            return args.Length == 0 ? s : string.Format(Culture, s, args);
        }

        /// <summary>Formats megabytes as gigabytes with one decimal ("12.3 GB" / "12,3 Go").</summary>
        public static string Gb(double mb) => (mb / 1024.0).ToString("0.0", Culture) + (Lang == "fr" ? " Go" : " GB");

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            ["tooltip"] = "MemWatch - {0}/{1} ({2}%)\nUnattributed: {3}",
            ["status"] = "Used: {0} of {1}  ·  unattributed: {2}",
            ["first_sample"] = "Taking the first reading…",
            ["open_dashboard"] = "Open dashboard",
            ["export"] = "Export for Claude (zip on the Desktop)",
            ["open_data"] = "Open data folder",
            ["check_updates"] = "Check for updates",
            ["auto_check"] = "Check for updates automatically",
            ["language"] = "Language / Langue",
            ["lang_auto"] = "Automatic (Windows language)",
            ["lang_en"] = "English",
            ["lang_fr"] = "Français",
            ["about"] = "MemWatch {0} on GitHub",
            ["quit"] = "Quit (and don't start with Windows)",
            ["installed_title"] = "MemWatch is installed",
            ["installed_text"] = "It starts with Windows. Click the chip icon to open the dashboard; right-click for options.",
            ["updated_title"] = "MemWatch updated",
            ["updated_text"] = "You now have version {0}.",
            ["export_preparing"] = "Preparing the export for Claude…",
            ["export_done"] = "Export created on the Desktop: {0}",
            ["export_failed"] = "Export failed: {0}",
            ["update_none"] = "You have the latest version ({0}).",
            ["update_available_title"] = "Update available",
            ["update_available_text"] = "MemWatch {0} is available (you have {1}).\n\nInstall it now? MemWatch restarts automatically and keeps all its data.",
            ["update_balloon"] = "Version {0} is available. Click here or right-click the icon › Check for updates.",
            ["update_downloading"] = "Downloading MemWatch {0}…",
            ["update_failed"] = "Update failed: {0}",
            ["update_check_failed"] = "Could not check for updates: {0}",
            ["uninstall_title"] = "Uninstall MemWatch",
            ["uninstall_confirm"] = "Uninstall MemWatch?\n\nYes: uninstall and delete the recorded memory history.\nNo: uninstall but keep the history (it will be reused if you reinstall).\nCancel: do nothing.",
            ["uninstall_done"] = "MemWatch has been uninstalled.",
            ["install_failed"] = "Installation failed: {0}",
            ["legacy_title"] = "Older MemWatch found",
            ["legacy_text"] = "The old PowerShell version of MemWatch is still installed and would record data at the same time.\n\nRemove it now? Windows will ask for administrator approval once (it was installed as administrator). Your history is kept.",
            ["legacy_failed"] = "The old version could not be removed automatically. Run Desinstaller.cmd from its folder, or delete the \"MemWatch\" task in Task Scheduler.",
            ["install_update"] = "Install update {0}",
            ["tooltip_update"] = "Update {0} available",
            ["advanced"] = "Advanced measurements (admin)…",
            ["advanced_title"] = "Advanced measurements",
            ["advanced_text"] = "MemWatch can measure where kernel memory goes page by page (page tables, driver-locked memory, hypervisor…), like RAMMap. Windows only allows this with administrator rights.\n\nMemWatch will create a scheduled task that runs a helper with administrator rights while MemWatch runs (one reading every 15 minutes). Windows asks for approval once.\n\nUse this menu again to turn it off.",
            ["advanced_on"] = "Advanced measurements are on. The first reading arrives within 15 minutes.",
            ["advanced_off"] = "Advanced measurements are off.",
        };

        private static readonly Dictionary<string, string> Fr = new Dictionary<string, string>
        {
            ["tooltip"] = "MemWatch - {0}/{1} ({2} %)\nNon attribuée : {3}",
            ["status"] = "Utilisée : {0} sur {1}  ·  non attribuée : {2}",
            ["first_sample"] = "Premier relevé en cours…",
            ["open_dashboard"] = "Ouvrir le tableau de bord",
            ["export"] = "Exporter pour Claude (zip sur le Bureau)",
            ["open_data"] = "Ouvrir le dossier des données",
            ["check_updates"] = "Rechercher une mise à jour",
            ["auto_check"] = "Rechercher les mises à jour automatiquement",
            ["language"] = "Language / Langue",
            ["lang_auto"] = "Automatique (langue de Windows)",
            ["lang_en"] = "English",
            ["lang_fr"] = "Français",
            ["about"] = "MemWatch {0} sur GitHub",
            ["quit"] = "Quitter (et ne plus lancer au démarrage)",
            ["installed_title"] = "MemWatch est installé",
            ["installed_text"] = "Il démarre avec Windows. Clique sur l'icône en forme de puce pour ouvrir le tableau de bord ; clic droit pour les options.",
            ["updated_title"] = "MemWatch mis à jour",
            ["updated_text"] = "Tu as maintenant la version {0}.",
            ["export_preparing"] = "Préparation de l'export pour Claude…",
            ["export_done"] = "Export créé sur le Bureau : {0}",
            ["export_failed"] = "Échec de l'export : {0}",
            ["update_none"] = "Tu as déjà la dernière version ({0}).",
            ["update_available_title"] = "Mise à jour disponible",
            ["update_available_text"] = "MemWatch {0} est disponible (tu as la {1}).\n\nL'installer maintenant ? MemWatch redémarre tout seul et garde toutes ses données.",
            ["update_balloon"] = "La version {0} est disponible. Clique ici ou clic droit sur l'icône › Rechercher une mise à jour.",
            ["update_downloading"] = "Téléchargement de MemWatch {0}…",
            ["update_failed"] = "Échec de la mise à jour : {0}",
            ["update_check_failed"] = "Impossible de vérifier les mises à jour : {0}",
            ["uninstall_title"] = "Désinstaller MemWatch",
            ["uninstall_confirm"] = "Désinstaller MemWatch ?\n\nOui : désinstaller et supprimer l'historique mémoire enregistré.\nNon : désinstaller mais garder l'historique (il sera repris en cas de réinstallation).\nAnnuler : ne rien faire.",
            ["uninstall_done"] = "MemWatch a été désinstallé.",
            ["install_failed"] = "Échec de l'installation : {0}",
            ["legacy_title"] = "Ancienne version de MemWatch détectée",
            ["legacy_text"] = "L'ancienne version PowerShell de MemWatch est toujours installée et enregistrerait les données en même temps.\n\nLa supprimer maintenant ? Windows demandera une fois l'autorisation administrateur (elle avait été installée en administrateur). Ton historique est conservé.",
            ["legacy_failed"] = "L'ancienne version n'a pas pu être supprimée automatiquement. Lance Desinstaller.cmd depuis son dossier, ou supprime la tâche « MemWatch » dans le Planificateur de tâches.",
            ["install_update"] = "Installer la mise à jour {0}",
            ["tooltip_update"] = "Mise à jour {0} disponible",
            ["advanced"] = "Mesures avancées (admin)…",
            ["advanced_title"] = "Mesures avancées",
            ["advanced_text"] = "MemWatch peut mesurer, page par page, où va la mémoire du noyau (tables de pages, mémoire verrouillée par les pilotes, hyperviseur…), comme RAMMap. Windows ne l'autorise qu'avec les droits administrateur.\n\nMemWatch va créer une tâche planifiée qui lance un module avec les droits administrateur tant que MemWatch tourne (un relevé toutes les 15 minutes). Windows demande l'autorisation une seule fois.\n\nPour arrêter, utilise de nouveau ce menu.",
            ["advanced_on"] = "Les mesures avancées sont activées. Le premier relevé arrive dans les 15 minutes.",
            ["advanced_off"] = "Les mesures avancées sont désactivées.",
        };

        /// <summary>Used by tests: both tables must have the same keys.</summary>
        public static bool TablesMatch()
        {
            if (En.Count != Fr.Count) return false;
            foreach (var k in En.Keys) if (!Fr.ContainsKey(k)) return false;
            return true;
        }
    }
}
