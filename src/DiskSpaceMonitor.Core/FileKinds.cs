namespace DiskSpaceMonitor;

/// <summary>What a file is, for the colour of the map. Unseen is the space the scan could not look into.</summary>
public enum FileKind { Video, Program, Data, Game, Picture, Text, Other, Unseen }

/// <summary>Kinds by the type of the file; a game is told by its folder, as its files have any types.</summary>
public static class FileKinds
{
    public const int Count = 8;

    private static readonly Dictionary<string, FileKind> Known = Make(
        (FileKind.Video, "mp4 mkv avi mov wmv webm m4v mpg mpeg m2ts flv vob 3gp mp3 flac wav m4a aac ogg opus wma mts braw"),
        (FileKind.Program, "exe dll sys msi msix appx cab so dylib lib pdb ocx drv mui winmd node pyd whl jar apk deb rpm msp mum cat efi com cpl scr rlib rmeta o obj a wasm nupkg"),
        (FileKind.Data, "gguf safetensors pt pth ckpt onnx bin db sqlite sqlite3 mdf ldf edb vhd vhdx vmdk vdi qcow2 iso img parquet npy npz h5 dat data pack idx blob ibd wim esd dmp etl bak"),
        (FileKind.Picture, "jpg jpeg png gif bmp tif tiff webp heic heif raw cr2 cr3 nef arw dng orf rw2 psd psb ai svg ico xcf kra avif jxl"),
        (FileKind.Text, "txt md log json jsonl xml yml yaml csv tsv html htm css js mjs cjs map tsx jsx py ipynb cs java kt c h cpp hpp cc rs go rb php swift sql sh ps1 bat cmd ini cfg conf toml tex pdf doc docx odt rtf xls xlsx ods ppt pptx odp epub fb2 djvu resx xaml csproj sln lock ts"),
        (FileKind.Game, "pak vpk uasset umap ucas utoc bsa ba2 rpf unity3d assets bundle wad pck forge arc xnb gcf sc2data big"));

    private static readonly HashSet<string> GameFolders = new(StringComparer.OrdinalIgnoreCase)
        { "steamapps", "Epic Games", "GOG Games", "XboxGames", "Riot Games", "Battle.net", "Ubisoft Game Launcher", "EA Games", "Origin Games" };

    private static Dictionary<string, FileKind> Make(params (FileKind Kind, string Types)[] all) =>
        all.SelectMany(one => one.Types.Split(' ').Select(type => ("." + type, one.Kind))).ToDictionary(pair => pair.Item1, pair => pair.Kind, StringComparer.OrdinalIgnoreCase);

    public static FileKind OfType(string? extension) => extension != null && Known.TryGetValue(extension, out var kind) ? kind : FileKind.Other;

    /// <summary>For a folder: the kind that takes most of it.</summary>
    public static FileKind Of(DiskTreeNode node)
    {
        if (node.Group is { } group) return group;
        if (node.Kind == "u") return FileKind.Unseen;
        if (node.IsDirectory)
        {
            var sums = Sums(node);
            return (FileKind)Array.IndexOf(sums, sums.Max());
        }
        return InGame(node) ? FileKind.Game : OfType(node.Extension);
    }

    /// <summary>Bytes of every kind inside, by the number of the kind.</summary>
    public static long[] Sums(DiskTreeNode node)
    {
        if (node.KindSums is { } known) return known;
        var sums = new long[Count];
        if (node.Group is { } group)
        {
            sums[(int)group] = node.Size;
            return node.KindSums = sums;
        }
        var game = InGame(node);
        var stack = new Stack<(DiskTreeNode Node, bool Game)>();
        stack.Push((node, game));
        while (stack.TryPop(out var next))
        {
            var (one, inGame) = next;
            if (one.Group is { } own) sums[(int)own] += one.Size;
            else if (one.Kind == "u") sums[(int)FileKind.Unseen] += one.Size;
            else if (one.Children.Count == 0) sums[(int)(inGame ? FileKind.Game : OfType(one.Extension))] += one.Size;
            else foreach (var child in one.Children) stack.Push((child, inGame || child.IsDirectory && GameFolders.Contains(child.Name)));
        }
        return node.KindSums = sums;
    }

    internal static bool IsGames(DiskTreeNode folder) => folder.IsDirectory && GameFolders.Contains(folder.Name);

    private static bool InGame(DiskTreeNode node)
    {
        for (var one = node; one != null; one = one.Parent) if (one.IsDirectory && GameFolders.Contains(one.Name)) return true;
        return false;
    }
}
