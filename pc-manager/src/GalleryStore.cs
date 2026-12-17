using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public sealed class GalleryStore
{
    public const string DefaultAlbum = "默认画集";
    public const string FavoriteAlbum = "收藏";
    private const string LegacyAlbum = "我的相册";
    public readonly string Root;
    public string DefaultAlbumName { get; private set; }
    private string AliasPath { get { return Path.Combine(Root, ".default-album-name"); } }
    private string AlbumOrderPath { get { return Path.Combine(Root,".album-order"); } }

    public GalleryStore(string root = null)
    {
        Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OSPTEKFrameManager", "Albums");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, DefaultAlbum));
        DefaultAlbumName = DefaultAlbum;
        if (File.Exists(AliasPath)) {
            string alias=File.ReadAllText(AliasPath).Trim();
            if (ValidName(alias) && alias!=LegacyAlbum && alias!=FavoriteAlbum &&
                (alias==DefaultAlbum || !Directory.Exists(Path.Combine(Root,alias))))
                DefaultAlbumName=alias;
        }
    }

    public string[] Albums()
    {
        var actual=new[] { DefaultAlbumName }.Concat(
            Directory.GetDirectories(Root).Select(Path.GetFileName)
                .Where(x => x != LegacyAlbum && x != DefaultAlbum && x != FavoriteAlbum)
                .OrderBy(x => x)).ToArray();
        string[] saved=File.Exists(AlbumOrderPath)?File.ReadAllLines(AlbumOrderPath):new string[0];
        return new[] { FavoriteAlbum }.Concat(saved.Where(actual.Contains))
            .Concat(actual.Where(x => !saved.Contains(x))).Distinct().ToArray();
    }
    public void ReorderAlbum(string moving,string before)
    {
        if(moving==FavoriteAlbum || before==FavoriteAlbum) return;
        var order=Albums().Where(x => x!=FavoriteAlbum).ToList();
        if(!order.Remove(moving) || !order.Contains(before)) return;
        order.Insert(order.IndexOf(before),moving);
        File.WriteAllLines(AlbumOrderPath,order);
    }

    public string CreateAlbum(string name)
    {
        name = (name ?? "").Trim();
        if (!ValidName(name))
            throw new ArgumentException("请输入有效的画集名称（不超过 50 个字符）。");
        if (name == LegacyAlbum || name == FavoriteAlbum)
            throw new IOException("这个名称已被系统画集使用。");
        if (name == DefaultAlbumName) throw new IOException("这个画集已经存在。");
        string path = Path.Combine(Root, name);
        if (Directory.Exists(path)) throw new IOException("这个画集已经存在。");
        Directory.CreateDirectory(path);
        return name;
    }

    private static bool ValidName(string name)
    {
        return !String.IsNullOrWhiteSpace(name) && name.Length <= 50 &&
            name != "." && name != ".." &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !name.EndsWith(".") && !name.EndsWith(" ");
    }

    public string RenameAlbum(string oldName, string newName)
    {
        if(oldName==FavoriteAlbum) throw new IOException("收藏画集不能重命名。");
        newName=(newName ?? "").Trim();
        if (!ValidName(newName) || newName==LegacyAlbum || newName==FavoriteAlbum)
            throw new ArgumentException("请输入有效的画集名称（不超过 50 个字符）。");
        if (String.Equals(oldName,newName,StringComparison.OrdinalIgnoreCase)) return oldName;
        if (Albums().Any(x => String.Equals(x,newName,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("这个画集已经存在。");
        string source=AlbumPath(oldName);
        if (oldName==DefaultAlbumName) {
            if (Directory.Exists(Path.Combine(Root,newName)))
                throw new IOException("这个画集已经存在。");
            File.WriteAllText(AliasPath,newName);
            DefaultAlbumName=newName;
            return newName;
        }
        string target=Path.Combine(Root,newName);
        if (Directory.Exists(target)) throw new IOException("这个画集已经存在。");
        Directory.Move(source,target);
        foreach(string metadata in new[] { ".gallery-order", ".gallery-favorite" }) {
            string file=Path.Combine(target,metadata);
            if (!File.Exists(file)) continue;
            string[] lines=File.ReadAllLines(file).Select(path =>
                String.Equals(Path.GetDirectoryName(path),source,
                              StringComparison.OrdinalIgnoreCase) ?
                    Path.Combine(target,Path.GetFileName(path)) : path).ToArray();
            File.WriteAllLines(file,lines);
        }
        return newName;
    }

    public string[] Photos(string album)
    {
        if(album==FavoriteAlbum) return Albums().Where(x => x!=FavoriteAlbum)
            .SelectMany(x => { var flagged=ReadList(x,".gallery-favorite");
                return Photos(x).Where(flagged.Contains); })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string path = AlbumPath(album);
        IEnumerable<string> files = Directory.GetFiles(path);
        if (album == DefaultAlbumName && Directory.Exists(LegacyPath))
            files = files.Concat(Directory.GetFiles(LegacyPath));
        var order = ReadOrder(album);
        var ranks = order.Select((item, index) => new { item, index })
            .GroupBy(x => x.item, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().index,
                          StringComparer.OrdinalIgnoreCase);
        return files.Where(IsImage)
            .OrderBy(x => ranks.ContainsKey(x) ? ranks[x] : Int32.MaxValue)
            .ThenByDescending(File.GetCreationTimeUtc).ToArray();
    }

    private HashSet<string> ReadList(string album, string name)
    {
        string path = Path.Combine(AlbumPath(album), name);
        return new HashSet<string>(File.Exists(path) ? File.ReadAllLines(path) :
                                   new string[0], StringComparer.OrdinalIgnoreCase);
    }

    private void SetFlag(string album, string path, string name, bool value)
    {
        RequirePhoto(album, path);
        var list = ReadList(album, name);
        if (value) list.Add(path); else list.Remove(path);
        File.WriteAllLines(Path.Combine(AlbumPath(album), name), list.ToArray());
    }

    public bool IsFavorite(string album, string path)
    {
        if(album==FavoriteAlbum) album=OwnerAlbum(path);
        return ReadList(album, ".gallery-favorite").Contains(path);
    }

    public void SetFavorite(string album, string path, bool value)
    {
        if(album==FavoriteAlbum) album=OwnerAlbum(path);
        SetFlag(album, path, ".gallery-favorite", value);
    }
    private string OwnerAlbum(string path)
    {
        return Albums().Where(x => x!=FavoriteAlbum).First(x => Photos(x)
            .Contains(path,StringComparer.OrdinalIgnoreCase));
    }

    public void Reorder(string album, string moving, string before)
    {
        if(album==FavoriteAlbum) throw new IOException("收藏画集按原画集顺序展示。");
        RequirePhoto(album, moving);
        if (before != null) RequirePhoto(album, before);
        var photos = Photos(album).ToList();
        photos.RemoveAll(x => String.Equals(x, moving, StringComparison.OrdinalIgnoreCase));
        int position = before == null ? photos.Count :
            photos.FindIndex(x => String.Equals(x, before, StringComparison.OrdinalIgnoreCase));
        if (position < 0) position = photos.Count;
        photos.Insert(position, moving);
        File.WriteAllLines(Path.Combine(AlbumPath(album), ".gallery-order"), photos);
    }

    public void CopyToAlbum(string sourceAlbum, string path, string targetAlbum)
    {
        if(sourceAlbum==FavoriteAlbum) sourceAlbum=OwnerAlbum(path);
        RequirePhoto(sourceAlbum, path);
        if (sourceAlbum == targetAlbum) throw new ArgumentException("照片已在当前画集。");
        Import(targetAlbum, new[] { path });
    }

    public int Import(string album, IEnumerable<string> files)
    {
        if(album==FavoriteAlbum) throw new IOException("请导入到普通画集，再收藏照片。");
        string folder = AlbumPath(album);
        int count = 0;
        foreach (string file in files)
        {
            if (!IsImage(file)) continue;
            string name = Path.GetFileNameWithoutExtension(file);
            string ext = Path.GetExtension(file).ToLowerInvariant();
            string destination = Path.Combine(folder, name + ext);
            for (int n = 2; File.Exists(destination) ||
                 (album == DefaultAlbumName &&
                  File.Exists(Path.Combine(LegacyPath, Path.GetFileName(destination)))); n++)
                destination = Path.Combine(folder, name + " (" + n + ")" + ext);
            File.Copy(file, destination);
            count++;
        }
        return count;
    }

    public void DeletePhoto(string album, string file)
    {
        if(album==FavoriteAlbum) { SetFavorite(album,file,false); return; }
        string full = RequirePhoto(album, file);
        File.Delete(full);
        if (File.Exists(full + ".frame-edit")) File.Delete(full + ".frame-edit");
        SetFlagAfterDelete(album, full, ".gallery-favorite");
        var order=ReadOrder(album);
        if(order.RemoveAll(x => String.Equals(x,full,StringComparison.OrdinalIgnoreCase))>0)
            File.WriteAllLines(Path.Combine(AlbumPath(album),".gallery-order"),order);
    }

    public int MovePhotos(string sourceAlbum, IEnumerable<string> paths, string targetAlbum)
    {
        if(sourceAlbum==FavoriteAlbum || targetAlbum==FavoriteAlbum)
            throw new IOException("收藏画集会自动同步，无需迁移。");
        if (sourceAlbum==targetAlbum) throw new ArgumentException("请选择其他画集。");
        string destinationFolder=AlbumPath(targetAlbum);
        string[] sources=paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => RequirePhoto(sourceAlbum,path)).ToArray();
        var sourceFavorite=ReadList(sourceAlbum,".gallery-favorite");
        var targetFavorite=ReadList(targetAlbum,".gallery-favorite");
        var sourceOrder=ReadOrder(sourceAlbum);
        var targetOrder=ReadOrder(targetAlbum);
        int moved=0;
        foreach(string source in sources) {
            string destination=UniquePath(targetAlbum,destinationFolder,source);
            File.Move(source,destination);
            string edit=source+".frame-edit";
            if(File.Exists(edit)) try { File.Move(edit,destination+".frame-edit"); }
                catch { File.Move(destination,source); throw; }
            if(sourceFavorite.Remove(source)) targetFavorite.Add(destination);
            sourceOrder.RemoveAll(x => String.Equals(x,source,StringComparison.OrdinalIgnoreCase));
            targetOrder.Add(destination);
            moved++;
        }
        WriteList(sourceAlbum,".gallery-favorite",sourceFavorite);
        WriteList(targetAlbum,".gallery-favorite",targetFavorite);
        File.WriteAllLines(Path.Combine(AlbumPath(sourceAlbum),".gallery-order"),sourceOrder);
        File.WriteAllLines(Path.Combine(destinationFolder,".gallery-order"),targetOrder);
        return moved;
    }

    private List<string> ReadOrder(string album)
    {
        string path=Path.Combine(AlbumPath(album),".gallery-order");
        return File.Exists(path)?File.ReadAllLines(path).ToList():new List<string>();
    }

    private void WriteList(string album,string file,IEnumerable<string> values)
    {
        File.WriteAllLines(Path.Combine(AlbumPath(album),file),values.ToArray());
    }

    private string UniquePath(string album,string folder,string source)
    {
        string stem=Path.GetFileNameWithoutExtension(source);
        string ext=Path.GetExtension(source);
        string candidate=Path.Combine(folder,stem+ext);
        for(int n=2; File.Exists(candidate) || File.Exists(candidate+".frame-edit") ||
            (album==DefaultAlbumName && File.Exists(Path.Combine(LegacyPath,
                Path.GetFileName(candidate)))); n++)
            candidate=Path.Combine(folder,stem+" ("+n+")"+ext);
        return candidate;
    }

    private void SetFlagAfterDelete(string album, string path, string name)
    {
        var list = ReadList(album, name);
        if (list.Remove(path))
            File.WriteAllLines(Path.Combine(AlbumPath(album), name), list.ToArray());
    }

    private string RequirePhoto(string album, string file)
    {
        if(album==FavoriteAlbum) album=OwnerAlbum(file);
        string folder = AlbumPath(album);
        string full = Path.GetFullPath(file);
        bool inCurrent = String.Equals(Path.GetDirectoryName(full), folder,
                                       StringComparison.OrdinalIgnoreCase);
        bool inLegacy = album == DefaultAlbumName &&
            String.Equals(Path.GetDirectoryName(full), LegacyPath,
                          StringComparison.OrdinalIgnoreCase);
        if (!inCurrent && !inLegacy)
            throw new ArgumentException("照片不属于当前画集。");
        if (!File.Exists(full) || !IsImage(full))
            throw new FileNotFoundException("照片不存在。", full);
        return full;
    }

    private string AlbumPath(string album)
    {
        if (String.IsNullOrEmpty(album) || album != Path.GetFileName(album))
            throw new ArgumentException("无效的画集。");
        string path = Path.Combine(Root, album==DefaultAlbumName?DefaultAlbum:album);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("画集不存在。");
        return path;
    }

    private string LegacyPath { get { return Path.Combine(Root, LegacyAlbum); } }

    private static bool IsImage(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp";
    }
}
