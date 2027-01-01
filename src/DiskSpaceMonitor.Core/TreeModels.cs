using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskSpaceMonitor;

/// <summary>
/// One node of the agent's pruned disk tree. Kinds: "d" directory, "f" file,
/// "o" folded small items of a directory, "u" space the scan could not see.
/// Short JSON names keep wsl-tree.json small.
/// </summary>
public sealed class DiskTreeNode
{
    [JsonPropertyName("n")] public string Name { get; set; } = "";
    [JsonPropertyName("s")] public long Size { get; set; }
    [JsonPropertyName("k")] public string Kind { get; set; } = "d";
    [JsonPropertyName("e")] public string? Extension { get; set; }
    [JsonPropertyName("fc")] public long FileCount { get; set; }
    [JsonPropertyName("c")] public List<DiskTreeNode> Children { get; set; } = new();
    [JsonIgnore] public DiskTreeNode? Parent { get; private set; }
    [JsonIgnore] internal long[]? KindSums { get; set; }
    /// <summary>In the tree by kinds: the kind of everything here.</summary>
    [JsonIgnore] public FileKind? Group { get; init; }
    /// <summary>In the tree by kinds: the same file in its folder.</summary>
    [JsonIgnore] public DiskTreeNode? Real { get; init; }
    [JsonIgnore] public bool IsDirectory => Kind == "d";

    [JsonIgnore]
    public string DisplayName => Kind switch
    {
        "o" => Phrase.Of("node.small", Phrase.Number(FileCount)),
        "u" => Phrase.Of("node.unseen"),
        _ => Name
    };

    /// <summary>Files inside, or 1 for a file itself.</summary>
    [JsonIgnore] public long Files => Kind == "f" ? 1 : FileCount;

    /// <summary>Small neighbours that lie on the map as one block. It is not among the children of the folder.</summary>
    internal static DiskTreeNode Rest(DiskTreeNode parent, IEnumerable<DiskTreeNode> small)
    {
        var rest = new DiskTreeNode { Kind = "o", Parent = parent, Group = parent.Group, KindSums = new long[FileKinds.Count] };
        foreach (var one in small)
        {
            rest.Size += one.Size;
            rest.FileCount += one.Files;
            var sums = FileKinds.Sums(one);
            for (var i = 0; i < sums.Length; i++) rest.KindSums[i] += sums[i];
        }
        return rest;
    }

    /// <summary>Other children instead of those it had.</summary>
    internal void Adopt(List<DiskTreeNode> children)
    {
        Children = children;
        foreach (var child in children) child.Parent = this;
        children.Sort((a, b) => b.Size.CompareTo(a.Size));
    }

    internal void Insert(DiskTreeNode child)
    {
        child.Parent = this;
        Children.Add(child);
        Children.Sort((a, b) => b.Size.CompareTo(a.Size));
    }

    [JsonIgnore]
    public string FullPath
    {
        get
        {
            if (Real != null) return Real.FullPath;
            if (Group != null) return ""; // A kind lies in no folder.
            var names = new List<string>();
            for (var node = Kind is "o" or "u" ? Parent ?? this : this; node is not null; node = node.Parent) names.Add(node.Name);
            names.Reverse();
            // Windows roots (C:\) join with backslashes, WSL ("/") with slashes.
            var separator = names[0].Contains('\\') ? '\\' : '/';
            var root = names[0].TrimEnd('/', '\\');
            return names.Count == 1 ? names[0] : root + separator + string.Join(separator, names.Skip(1));
        }
    }

    /// <summary>Children are sorted by size, so the first-child chain is the biggest leaf.</summary>
    public DiskTreeNode DominantLeaf()
    {
        var node = this;
        while (node.Children.Count > 0) node = node.Children[0];
        return node;
    }

    public IEnumerable<DiskTreeNode> PathFromRoot()
    {
        var chain = new List<DiskTreeNode>();
        for (var node = this; node is not null; node = node.Parent) chain.Add(node);
        chain.Reverse();
        return chain;
    }

    /// <summary>Iterative: deep trees (node_modules) must not overflow the stack.</summary>
    internal void LinkParents()
    {
        var stack = new Stack<DiskTreeNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var child in node.Children) { child.Parent = node; stack.Push(child); }
        }
    }
}

public sealed class ExtensionStat
{
    public string Ext { get; set; } = "";
    public long Size { get; set; }
    public long Count { get; set; }
}

public sealed class DiskTreeSnapshot
{
    // Each tree level is an object plus a "c" array: the default depth of 64 would
    // reject ordinary nested paths such as node_modules chains.
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, MaxDepth = 1024 };

    public int SchemaVersion { get; set; }
    public string? RequestId { get; set; }
    /// <summary>Windows scans only: whether the scan ran elevated and with backup privilege.</summary>
    public bool? Elevated { get; set; }
    public bool? BackupPrivilege { get; set; }
    public long HardLinkDuplicateBytes { get; set; }
    public long CloudFiles { get; set; }
    public long CloudBytes { get; set; }
    public string Root { get; set; } = "/";
    /// <summary>Folders at the top in the order their reading ended: the map keeps them in it. Null for a scan of WSL.</summary>
    public List<string>? ReadOrder { get; set; }
    public DateTimeOffset? Timestamp { get; set; }
    public double DurationSeconds { get; set; }
    public long ScannedBytes { get; set; }
    public long ScannedFiles { get; set; }
    public long UnaccountedBytes { get; set; }
    public int ErrorCount { get; set; }
    public List<string> ErrorSamples { get; set; } = new();
    public List<ExtensionStat> Extensions { get; set; } = new();
    public DiskTreeNode? Tree { get; set; }

    public static DiskTreeSnapshot Parse(string json)
    {
        var result = JsonSerializer.Deserialize<DiskTreeSnapshot>(json, Options) ?? throw new InvalidDataException("The tree file is empty");
        if (result.SchemaVersion != 1 || result.Tree is null) throw new InvalidDataException("Unknown schema of the tree file");
        result.Tree.LinkParents();
        return result;
    }

    private static readonly JsonSerializerOptions SaveOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 1024,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public void Save(string path) => Save(path, path + ".tmp", null);

    /// <param name="written">The time the file is to have: that of the scan, when the map has only been brought up to date.</param>
    internal void Save(string path, string temp, DateTime? written)
    {
        using (var stream = File.Create(temp)) JsonSerializer.Serialize(stream, this, SaveOptions);
        if (written is { } time) File.SetLastWriteTime(temp, time);
        File.Move(temp, path, true);
    }
}

/// <summary>Progress of the agent's tree scan, embedded in wsl-metrics.json.</summary>
public sealed class TreeScanStatus
{
    public string State { get; set; } = "idle";
    public string? RequestId { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long Files { get; set; }
    public long Bytes { get; set; }
    /// <summary>Bytes of the biggest types of files read so far.</summary>
    public Dictionary<string, long>? Types { get; set; }
    public string? Error { get; set; }
}

/// <summary>File type rules shared with wsl/treescan.py; keep the two in sync.</summary>
public static class FileTypes
{
    public const string NoExtension = "(none)";
    public const string NotFile = "(not a file)";
    public const string OtherTypes = "(other)";

    public static string Extension(string name)
    {
        var parts = name.ToLowerInvariant().Split('.');
        var count = parts.Length;
        // libfoo.so.1.2 -> .so: numeric version suffixes are not a type.
        while (count > 2 && parts[count - 1].Length > 0 && parts[count - 1].All(char.IsAsciiDigit)) count--;
        if (count < 2 || parts[0].Length == 0 && count == 2 || parts[count - 1].Length == 0) return NoExtension;
        var ext = "." + parts[count - 1];
        // Hash-like suffixes (cache entries, object stores) are not real types.
        return ext.Length <= 10 ? ext : NoExtension;
    }
}

public static class Units
{
    private const double Kilo = 1024;

    /// <summary>In units of 1024, as Windows shows them. Short: a disk is not weighed to a gram.</summary>
    public static string Bytes(double bytes) => bytes switch
    {
        >= Kilo * Kilo * Kilo => Phrase.Of("unit.gb", Short(bytes / Kilo / Kilo / Kilo)),
        >= Kilo * Kilo => Phrase.Of("unit.mb", Short(bytes / Kilo / Kilo)),
        >= Kilo => Phrase.Of("unit.kb", Short(bytes / Kilo)),
        _ => Phrase.Of("unit.b", Phrase.Number(bytes, "0")),
    };

    public static string GiB(double value) => Bytes(Math.Max(0, value) * Kilo * Kilo * Kilo);

    private static string Short(double value) => Phrase.Number(value, value < 10 ? "0.#" : "#,0");
}
