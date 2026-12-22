using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace OnAirDeck.UnityManager
{
    /// <summary>
    /// Who this PC is, for the server's per-license device limit. Computed once per domain load.
    /// The raw hardware id never leaves the PC; only its salted SHA-256 is sent.
    /// </summary>
    internal static class DeviceIdentity
    {
        public const string HashHeader = "X-OnAirDeck-Device";
        public const string NameHeader = "X-OnAirDeck-Device-Name";
        public const string PlatformHeader = "X-OnAirDeck-Device-Platform";
        public const string MachineHeader = DeviceIdentityCore.MachineHeaderName;

        /// <summary>64 hex characters, or "" when Unity cannot supply a hardware id.</summary>
        private static readonly string RawId = SystemInfo.deviceUniqueIdentifier;
        private static readonly string PlainHash = DeviceIdentityCore.Hash(RawId);
        public static string Hash
        {
            get
            {
                var salt = DevServer.DeviceSalt;   // "" unless ATELIER_DEV_SERVER is defined and the pref is set
                return salt.Length == 0 ? PlainHash : DeviceIdentityCore.Hash(RawId, salt);
            }
        }
        /// <summary>The Windows machine id (read once); "" on other systems or when it cannot be read.</summary>
        private static readonly string RawMachineId = ReadMachineId();
        /// <summary>64 hex characters, or "" (no machine id, no device hash, or nothing the device hash does not already say).</summary>
        public static string MachineHash
        {
            get
            {
                var device = Hash;
                return device.Length == 0 ? "" : DeviceIdentityCore.MachineHash(RawMachineId, DevServer.DeviceSalt, device);
            }
        }
        /// <summary>URI-escaped computer name (what is sent). Use <see cref="DisplayName"/> to show it.</summary>
        public static readonly string Name = DeviceIdentityCore.Name(SystemInfo.deviceName);
        public static readonly string Platform = DeviceIdentityCore.Platform(SystemInfo.operatingSystemFamily.ToString());
        /// <summary>The computer name as typed (for the window).</summary>
        public static readonly string DisplayName = SystemInfo.deviceName ?? "";

        public static void Apply(UnityWebRequest request)
        {
            if (Hash.Length > 0) request.SetRequestHeader(HashHeader, Hash);
            if (Name.Length > 0) request.SetRequestHeader(NameHeader, Name);
            if (Platform.Length > 0) request.SetRequestHeader(PlatformHeader, Platform);
            var machine = MachineHash;
            if (machine.Length > 0) request.SetRequestHeader(MachineHeader, machine);
        }

#if UNITY_EDITOR_WIN
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
        private static extern int RegGetValue(IntPtr key, string subKey, string value, uint flags, IntPtr type, StringBuilder data, ref uint dataBytes);
        private const int LocalMachineKey = unchecked((int)0x80000002);   // HKEY_LOCAL_MACHINE
        private const uint OnlyStrings = 0x00000002;                      // RRF_RT_REG_SZ
        private const uint View64 = 0x00010000;                           // RRF_SUBKEY_WOW6464KEY
#endif

        /// <summary>HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid. Never throws: without it the header is simply not sent.</summary>
        private static string ReadMachineId()
        {
#if UNITY_EDITOR_WIN
            try
            {
                // The 64-bit view first: it is where Windows keeps the value and what the other Manager reads, whatever
                // this process is. Without the flag as a second try (a Windows that does not know it).
                // Constants only: this runs from a static field initializer, before any static field declared below it is set.
                foreach (var flags in new[] { OnlyStrings | View64, OnlyStrings })
                {
                    var data = new StringBuilder(256);
                    var bytes = (uint)(data.Capacity * 2);
                    var status = RegGetValue(new IntPtr(LocalMachineKey), "SOFTWARE\\Microsoft\\Cryptography", "MachineGuid", flags, IntPtr.Zero, data, ref bytes);
                    if (status == 0) return data.ToString();
                }
                return "";
            }
            catch (Exception)
            {
                return "";
            }
#else
            return "";
#endif
        }
    }
}
