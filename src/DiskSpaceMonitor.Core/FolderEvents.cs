using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskSpaceMonitor;

/// <summary>
/// What Windows tells about the changes under a folder, in batches. FileSystemWatcher wakes up for every event and makes several strings
/// out of each; here the events gather at Windows meanwhile, and a name is only looked at where it lies.
/// </summary>
internal sealed unsafe class FolderEvents : IDisposable
{
    [Flags] internal enum Kinds { Files = 1, Folders = 2, Size = 8 }
    internal enum What { Came = 1, Left, Changed, OldName, NewName }
    /// <param name="name">From the watched folder on. Valid only during the call.</param>
    internal delegate void Told(What what, ReadOnlySpan<char> name);

    // Windows keeps this much between the calls: about three thousand events.
    private const int Size = 512 * 1024;
    private const int Pause = 250;
    private readonly SafeFileHandle folder;
    private readonly Kinds kinds;
    private readonly Told told;
    private readonly Action<Win32Exception?> lost;
    private readonly ManualResetEventSlim ended = new();
    private readonly Thread thread;

    /// <param name="lost">Some events were too many to keep (null), or there will be no more of them (the reason).</param>
    /// <exception cref="Win32Exception">The folder cannot be watched.</exception>
    internal FolderEvents(string path, Kinds kinds, Told told, Action<Win32Exception?> lost)
    {
        (this.kinds, this.told, this.lost) = (kinds, told, lost);
        folder = CreateFileW(path, 1, 7, 0, 3, 0x02000000, 0);
        if (folder.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        thread = new Thread(Listen, 128 * 1024) { IsBackground = true, Name = "changes of files" };
        thread.Start();
    }

    private void Listen()
    {
        var buffer = (byte*)NativeMemory.Alloc(Size);
        try
        {
            while (!ended.IsSet)
            {
                if (!ReadDirectoryChangesW(folder, buffer, Size, true, (uint)kinds, out var length, 0, 0))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (ended.IsSet) return;
                    if (error != 1022) { lost(new Win32Exception(error)); return; } // ERROR_NOTIFY_ENUM_DIR: too many.
                    length = 0;
                }
                if (length == 0) lost(null);
                else
                    for (var item = buffer; ; item += *(uint*)item)
                    {
                        // FILE_NOTIFY_INFORMATION: next, action, length of the name in bytes, name.
                        told((What)(*(int*)(item + 4)), new(item + 12, *(int*)(item + 8) / sizeof(char)));
                        if (*(uint*)item == 0) break;
                    }
                ended.Wait(Pause);
            }
        }
        finally { NativeMemory.Free(buffer); }
    }

    public void Dispose()
    {
        ended.Set();
        // The thread may be just about to ask, so once is not enough.
        do CancelIoEx(folder, 0); while (!thread.Join(20));
        folder.Dispose();
        ended.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadDirectoryChangesW(SafeFileHandle folder, void* buffer, int size, bool subtree, uint filter, out int returned, nint overlapped, nint routine);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle folder, nint overlapped);
}
