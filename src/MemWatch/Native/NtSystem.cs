using System;
using System.Runtime.InteropServices;

namespace MemWatch.Native
{
    /// <summary>Thin wrappers around NtQuerySystemInformation and token privileges.</summary>
    internal static class NtSystem
    {
        public const int SystemPoolTagInformation = 22;
        public const int SystemSuperfetchInformation = 79;

        public const int StatusSuccess = 0;
        public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
        public const int StatusBufferTooSmall = unchecked((int)0xC0000023);
        public const int StatusAccessDenied = unchecked((int)0xC0000022);
        public const int StatusPrivilegeNotHeld = unchecked((int)0xC0000061);

        [DllImport("ntdll.dll")]
        public static extern int NtQuerySystemInformation(int systemInformationClass, IntPtr systemInformation, int systemInformationLength, out int returnLength);

        public static string StatusText(int status)
        {
            switch (status)
            {
                case StatusAccessDenied: return "access denied";
                case StatusPrivilegeNotHeld: return "privilege not held (needs administrator)";
                case StatusInfoLengthMismatch: return "length mismatch";
                case StatusBufferTooSmall: return "buffer too small";
                default: return "NTSTATUS 0x" + status.ToString("X8");
            }
        }

        // ------------------------------------------------------------------ privileges
        [StructLayout(LayoutKind.Sequential)]
        private struct Luid { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges { public int Count; public Luid Luid; public int Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int len, IntPtr prev, IntPtr retLen);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        /// <summary>Enables a privilege the token already holds (administrators hold it disabled). False if not held.</summary>
        public static bool EnablePrivilege(string name)
        {
            const int TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 2, ERROR_NOT_ALL_ASSIGNED = 1300;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
            try
            {
                if (!LookupPrivilegeValue(null, name, out var luid)) return false;
                var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() != ERROR_NOT_ALL_ASSIGNED;
            }
            finally { CloseHandle(token); }
        }

        public static bool IsElevated()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>Raised when a native query fails; Status holds the NTSTATUS.</summary>
    internal sealed class NativeQueryException : Exception
    {
        public int Status { get; }
        public NativeQueryException(string what, int status) : base(what + ": " + NtSystem.StatusText(status)) { Status = status; }
        public bool IsAccessProblem => Status == NtSystem.StatusAccessDenied || Status == NtSystem.StatusPrivilegeNotHeld;
    }
}
