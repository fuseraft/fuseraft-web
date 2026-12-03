using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace fuseraft.Web.Services.Users;

/// <summary>
/// Paths with every symbolic link followed, so a link an agent made in a workspace can't stand in for a path outside it.
/// </summary>
public static class RealPath
{
    /// <summary>
    /// <paramref name="path"/> made absolute, with links resolved through its longest existing part; the rest is
    /// appended as written, since what doesn't exist yet can't be a link.
    /// </summary>
    public static string Resolve(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return full;

        var existing = full;
        var rest = new Stack<string>();
        while (true)
        {
            if (Native(existing) is { } real)
                return rest.Aggregate(real, (acc, part) => Path.Combine(acc, part));
            var parent = Path.GetDirectoryName(existing);
            if (parent is null) return full;
            rest.Push(Path.GetFileName(existing));
            existing = parent;
        }
    }

    /// <summary>The path the kernel has for an open file, wherever the name used to open it pointed; null where it can't tell.</summary>
    public static string? Of(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            var link = new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;
            return link is null || link.EndsWith(" (deleted)") ? null : link;
        }
        catch (IOException) { return null; }
    }

    private static string? Native(string path)
    {
        var resolved = realpath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(resolved); }
        finally { free(resolved); }
    }

    [DllImport("libc")]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [DllImport("libc")]
    private static extern void free(IntPtr pointer);
}
