using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskSpaceMonitor;

/// <summary>
/// Lists a directory together with the space each file takes on disk and its file id.
/// Windows returns both in the listing itself, so files are never opened: that is what
/// makes compressed, sparse and hard-linked files cheap to count correctly.
/// </summary>
internal sealed unsafe class DirectoryReader : IDisposable
{
    private const int BufferSize = 64 * 1024, FileIdBothDirectoryInfo = 10, NoMoreFiles = 18, FileNotFound = 2;
    private byte* buffer = (byte*)NativeMemory.Alloc(BufferSize);

    public readonly record struct Entry(string Name, FileAttributes Attributes, long Length, long Allocated, long Id)
    {
        public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    }

    /// <summary>Fills the list; entries read before an error stay in it.</summary>
    /// <exception cref="Win32Exception">The directory cannot be opened or read to the end.</exception>
    public void Read(string path, List<Entry> entries)
    {
        ObjectDisposedException.ThrowIf(buffer is null, this);
        entries.Clear();
        // The prefix allows paths over 260 characters. Backup semantics is what opens a directory.
        using var handle = CreateFileW(@"\\?\" + path, 1, 7, 0, 3, 0x02000000, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        while (GetFileInformationByHandleEx(handle, FileIdBothDirectoryInfo, buffer, BufferSize))
        {
            for (var item = buffer; ; item += *(uint*)item)
            {
                // FILE_ID_BOTH_DIR_INFO: size 40, allocation 48, attributes 56, name length 60, id 96, name 104.
                var name = new ReadOnlySpan<char>(item + 104, *(int*)(item + 60) / sizeof(char));
                if (name is not "." and not "..")
                    entries.Add(new Entry(name.ToString(), (FileAttributes)(*(uint*)(item + 56)), *(long*)(item + 40), *(long*)(item + 48), *(long*)(item + 96)));
                if (*(uint*)item == 0) break;
            }
        }
        // An empty volume root has not even "." and reports "file not found".
        if (Marshal.GetLastPInvokeError() is var error and not NoMoreFiles and not FileNotFound) throw new Win32Exception(error);
    }

    public void Dispose()
    {
        NativeMemory.Free(buffer);
        buffer = null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, void* buffer, uint size);
}
