using static Faultline.Rewriter.DefaultRewriteRules;

namespace Faultline.Rewriter;

internal static class FileRewriteRules
{
    public static IReadOnlyList<RewriteRule> Rules { get; } =
    [
        // Async File operations
        Call("System.IO.File", "ReadAllBytesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllBytesAsync"),
        Call("System.IO.File", "WriteAllBytesAsync", ["System.String", "System.Byte[]", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllBytesAsync"),
        Call("System.IO.File", "WriteAllBytesAsync", ["System.String", "System.ReadOnlyMemory`1<System.Byte>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllBytesAsync"),
        Call("System.IO.File", "ReadAllTextAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllTextAsync"),
        Call("System.IO.File", "ReadAllTextAsync", ["System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.ReadOnlyMemory`1<System.Char>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.ReadOnlyMemory`1<System.Char>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "ReadAllLinesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllLinesAsync"),
        Call("System.IO.File", "ReadAllLinesAsync", ["System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllLinesAsync"),
        Call("System.IO.File", "WriteAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllLinesAsync"),
        Call("System.IO.File", "WriteAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllLinesAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.ReadOnlyMemory`1<System.Char>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.ReadOnlyMemory`1<System.Char>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllLinesAsync"),
        Call("System.IO.File", "AppendAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllLinesAsync"),

        // Sync File & FileStream operations
        Call("System.IO.File", "Exists", ["System.String"], "Faultline.Interception.SimFileHooks", "Exists"),
        Call("System.IO.File", "Delete", ["System.String"], "Faultline.Interception.SimFileHooks", "Delete"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode", "System.IO.FileAccess"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileStreamOptions"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "OpenRead", ["System.String"], "Faultline.Interception.SimFileHooks", "OpenRead"),
        Call("System.IO.File", "OpenWrite", ["System.String"], "Faultline.Interception.SimFileHooks", "OpenWrite"),
        Call("System.IO.File", "Create", ["System.String"], "Faultline.Interception.SimFileHooks", "Create"),
        Call("System.IO.File", "Create", ["System.String", "System.Int32"], "Faultline.Interception.SimFileHooks", "Create"),
        Call("System.IO.File", "Create", ["System.String", "System.Int32", "System.IO.FileOptions"], "Faultline.Interception.SimFileHooks", "Create"),
        Call("System.IO.File", "ReadAllBytes", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "ReadAllBytes"),
        Call("System.IO.File", "WriteAllBytes", ["System.String", "System.Byte[]"], "Faultline.Interception.SimSyncFileHooks", "WriteAllBytes"),
        Call("System.IO.File", "ReadAllText", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "ReadAllText"),
        Call("System.IO.File", "ReadAllText", ["System.String", "System.Text.Encoding"], "Faultline.Interception.SimSyncFileHooks", "ReadAllText"),
        Call("System.IO.File", "WriteAllText", ["System.String", "System.String"], "Faultline.Interception.SimSyncFileHooks", "WriteAllText"),
        Call("System.IO.File", "WriteAllText", ["System.String", "System.String", "System.Text.Encoding"], "Faultline.Interception.SimSyncFileHooks", "WriteAllText"),
        Call("System.IO.File", "ReadAllLines", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "ReadAllLines"),
        Call("System.IO.File", "ReadAllLines", ["System.String", "System.Text.Encoding"], "Faultline.Interception.SimSyncFileHooks", "ReadAllLines"),
        Call("System.IO.File", "WriteAllLines", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>"], "Faultline.Interception.SimSyncFileHooks", "WriteAllLines"),
        Call("System.IO.File", "WriteAllLines", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Text.Encoding"], "Faultline.Interception.SimSyncFileHooks", "WriteAllLines"),
        Call("System.IO.File", "Move", ["System.String", "System.String"], "Faultline.Interception.SimSyncFileHooks", "Move"),
        Call("System.IO.File", "Move", ["System.String", "System.String", "System.Boolean"], "Faultline.Interception.SimSyncFileHooks", "Move"),
        Call("System.IO.File", "Copy", ["System.String", "System.String"], "Faultline.Interception.SimSyncFileHooks", "Copy"),
        Call("System.IO.File", "Copy", ["System.String", "System.String", "System.Boolean"], "Faultline.Interception.SimSyncFileHooks", "Copy"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32", "System.Boolean"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32", "System.IO.FileOptions"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileStreamOptions"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),

        // Directory operations
        Call("System.IO.Directory", "Exists", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "DirectoryExists"),
        Call("System.IO.Directory", "CreateDirectory", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "CreateDirectory"),
        Call("System.IO.Directory", "Delete", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "DeleteDirectory"),
        Call("System.IO.Directory", "Delete", ["System.String", "System.Boolean"], "Faultline.Interception.SimSyncFileHooks", "DeleteDirectory"),
        Call("System.IO.Directory", "GetFiles", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "GetFiles"),
        Call("System.IO.Directory", "GetFiles", ["System.String", "System.String"], "Faultline.Interception.SimSyncFileHooks", "GetFiles"),
        Call("System.IO.Directory", "GetFiles", ["System.String", "System.String", "System.IO.SearchOption"], "Faultline.Interception.SimSyncFileHooks", "GetFiles"),
        Call("System.IO.Directory", "EnumerateFiles", ["System.String"], "Faultline.Interception.SimSyncFileHooks", "EnumerateFiles"),
        Call("System.IO.Directory", "EnumerateFiles", ["System.String", "System.String"], "Faultline.Interception.SimSyncFileHooks", "EnumerateFiles"),
        Call("System.IO.Directory", "EnumerateFiles", ["System.String", "System.String", "System.IO.SearchOption"], "Faultline.Interception.SimSyncFileHooks", "EnumerateFiles"),
    ];
}
