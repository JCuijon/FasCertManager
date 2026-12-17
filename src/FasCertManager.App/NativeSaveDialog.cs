using System.Runtime.InteropServices;

namespace FasCertManager.App;

/// <summary>Classic Win32 "Save as" dialog. Works the same in unpackaged, elevated and non-elevated apps (the WinRT FileSavePicker does not).</summary>
internal static class NativeSaveDialog
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public IntPtr hwndOwner, hInstance;
        public string lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter, nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public string? lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir, lpstrTitle;
        public int Flags;
        public short nFileOffset, nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData, lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved, FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAME ofn);

    [DllImport("comdlg32.dll")]
    private static extern int CommDlgExtendedError();

    /// <param name="filters">(description, extension without dot) pairs; the first is the default.</param>
    /// <returns>The chosen path (extension added when missing), or null when cancelled.</returns>
    public static string? Show(IntPtr owner, string title, string suggestedName, params (string Description, string Ext)[] filters)
    {
        const int Chars = 1024;
        IntPtr buf = Marshal.AllocHGlobal(Chars * 2);
        try
        {
            var init = suggestedName.Length < Chars - 1 ? suggestedName : suggestedName.Substring(0, Chars - 2);
            for (int i = 0; i < Chars; i++) Marshal.WriteInt16(buf, i * 2, 0);
            for (int i = 0; i < init.Length; i++) Marshal.WriteInt16(buf, i * 2, init[i]);

            string filter = string.Concat(filters.Select(f => $"{f.Description} (*.{f.Ext})\0*.{f.Ext}\0")) + "\0";
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                hwndOwner = owner,
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile = buf,
                nMaxFile = Chars,
                lpstrTitle = title,
                lpstrDefExt = filters[0].Ext,
                Flags = 0x00000002 /*OVERWRITEPROMPT*/ | 0x00000008 /*NOCHANGEDIR*/ | 0x00000800 /*PATHMUSTEXIST*/ | 0x00080000 /*EXPLORER*/,
            };
            if (!GetSaveFileNameW(ref ofn))
            {
                int err = CommDlgExtendedError();
                if (err == 0) return null;   // cancelled
                throw new InvalidOperationException($"The Save As dialog failed (error 0x{err:X}).");
            }
            string path = Marshal.PtrToStringUni(buf) ?? "";
            if (path.Length == 0) return null;
            if (string.IsNullOrEmpty(Path.GetExtension(path)))
                path += "." + filters[Math.Clamp(ofn.nFilterIndex, 1, filters.Length) - 1].Ext;
            return path;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
