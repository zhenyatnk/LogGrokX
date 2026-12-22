using System;
using System.Runtime.InteropServices;

namespace LogGrokX.Platform;

/// <summary>Checks the Authenticode signature of a downloaded installer.</summary>
internal static class InstallerSignature
{
    private const int TrustProviderUnknown = unchecked((int)0x800B0001);
    private const int TrustSubjectFormUnknown = unchecked((int)0x800B0003);
    private const int TrustNoSignature = unchecked((int)0x800B0100);

    private const uint UiNone = 2;
    private const uint RevokeNone = 0;
    private const uint ChoiceFile = 1;
    private const uint StateActionIgnore = 0;
    private const uint CacheOnlyUrlRetrieval = 0x1000;

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>
    /// Accepts a valid signature or no signature at all (releases may be unsigned);
    /// rejects a signature that is present but broken or untrusted.
    /// </summary>
    public static bool IsValidOrAbsent(string path)
    {
        var pathPointer = Marshal.StringToCoTaskMemUni(path);
        var filePointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo
            {
                Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPointer
            }, filePointer, false);
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = UiNone,
                RevocationChecks = RevokeNone,
                UnionChoice = ChoiceFile,
                File = filePointer,
                StateAction = StateActionIgnore,
                ProviderFlags = CacheOnlyUrlRetrieval
            };

            var action = GenericVerifyV2;
            var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (result == 0)
                return true;

            // TRUST_E_NOSIGNATURE is also returned for damaged signatures; the last error tells them apart.
            return result == TrustNoSignature &&
                Marshal.GetLastPInvokeError() is TrustNoSignature or TrustSubjectFormUnknown or TrustProviderUnknown;
        }
        finally
        {
            Marshal.FreeCoTaskMem(filePointer);
            Marshal.FreeCoTaskMem(pathPointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint Size;
        public IntPtr FilePath;
        public IntPtr File;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);
}
