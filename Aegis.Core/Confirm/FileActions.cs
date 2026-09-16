using System.IO;
using System.Runtime.InteropServices;
using Aegis.Core.Tools;

namespace Aegis.Core.Confirm;

/// <summary>
/// SEC2/SEC3: the ONLY home for destructive file operations. Every method requires an
/// ApprovalToken — minted solely by ConfirmationGate — so a file write/delete/move is
/// structurally impossible without passing the gate (a new file tool that skips it won't
/// compile against these). PathGuard blocks protected locations even with a token. Deletes go
/// to the Recycle Bin, so even an approved mistake is recoverable.
/// </summary>
public static class FileActions
{
    public static void Write(ApprovalToken approval, string path, string content)
    {
        ArgumentNullException.ThrowIfNull(approval);
        Guard(path);
        File.WriteAllText(path, content);
    }

    /// <summary>Write binary content (e.g. a generated .docx/.xlsx). Same gate + PathGuard invariant as
    /// <see cref="Write(ApprovalToken,string,string)"/>: impossible without an approval token.</summary>
    public static void WriteBytes(ApprovalToken approval, string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(approval);
        Guard(path);
        File.WriteAllBytes(path, bytes);
    }

    public static void Move(ApprovalToken approval, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(approval);
        Guard(from); // moving OUT of a location mutates it
        Guard(to);
        File.Move(from, to, overwrite: false);
    }

    /// <summary>Delete a file or folder to the Recycle Bin (recoverable), not permanently.</summary>
    public static void RecycleDelete(ApprovalToken approval, string path)
    {
        ArgumentNullException.ThrowIfNull(approval);
        Guard(path);
        Recycle(path);
    }

    private static void Guard(string path)
    {
        if (!PathGuard.CanWrite(path, out var why)) throw new InvalidOperationException(why);
    }

    // ---- Recycle Bin via the shell (FOF_ALLOWUNDO) ----
    private static void Recycle(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + '\0' + '\0', // double-null-terminated list
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        var rc = SHFileOperation(ref op);
        if (rc != 0) throw new IOException($"Recycle delete failed (shell code {rc}).");
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
