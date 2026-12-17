using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;

class GalleryStoreCheck
{
    static void Main()
    {
        CheckImport();
        CheckLegacyAlbum();
        CheckGalleryActions();
        CheckRenameAndMove();
        CheckFavoritesAlbum();
        CheckWifiScanParser();
        Console.WriteLine("Gallery and Wi-Fi checks passed");
    }

    static void CheckFavoritesAlbum()
    {
        string root=Path.Combine(Path.GetTempPath(),"FavoritesCheck"+Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(root);
            string source=Path.Combine(root,"source.png");
            using(var image=new Bitmap(8,8)) image.Save(source);
            var store=new GalleryStore(Path.Combine(root,"albums"));
            store.CreateAlbum("旅行");
            store.CreateAlbum("草稿");
            store.ReorderAlbum("旅行",store.DefaultAlbumName);
            if(store.Albums()[0]!=GalleryStore.FavoriteAlbum || store.Albums()[1]!="旅行")
                throw new Exception("Album order did not keep favorites first");
            store.Import("旅行",new[] { source });
            string photo=store.Photos("旅行")[0];
            if(!store.Albums().Contains(GalleryStore.FavoriteAlbum) ||
                store.Photos(GalleryStore.FavoriteAlbum).Length!=0)
                throw new Exception("Favorites album missing");
            store.SetFavorite("旅行",photo,true);
            if(store.Photos(GalleryStore.FavoriteAlbum).Single()!=photo)
                throw new Exception("Favorite did not sync");
            store.DeletePhoto(GalleryStore.FavoriteAlbum,photo);
            if(store.Photos(GalleryStore.FavoriteAlbum).Length!=0 || !File.Exists(photo))
                throw new Exception("Removing favorite deleted original");
            try { store.RenameAlbum(GalleryStore.FavoriteAlbum,"新名字");
                throw new Exception("Favorites album was renamed"); }
            catch(IOException) { }
        } finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
    }

    static void CheckRenameAndMove()
    {
        string root=Path.Combine(Path.GetTempPath(),
            "BearGalleryCheck"+Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(root);
            string source=Path.Combine(root,"photo.png");
            using(var image=new Bitmap(8,8)) image.Save(source);
            string albums=Path.Combine(root,"albums");
            var store=new GalleryStore(albums);
            store.CreateAlbum("小猫");
            store.Import(GalleryStore.DefaultAlbum,new[] {source,source});
            store.Import("小猫",new[] {source});
            string first=store.Photos(GalleryStore.DefaultAlbum)[0];
            File.WriteAllText(first+".frame-edit","saved edit");
            store.SetFavorite(GalleryStore.DefaultAlbum,first,true);
            store.RenameAlbum(GalleryStore.DefaultAlbum,"熊熊画集");
            store=new GalleryStore(albums);
            if(store.DefaultAlbumName!="熊熊画集" ||
               store.Photos("熊熊画集").Length!=2 ||
               store.Albums().Contains(GalleryStore.DefaultAlbum))
                throw new Exception("Default album rename did not persist");
            if(store.MovePhotos("熊熊画集",new[] {first},"小猫")!=1 ||
               store.Photos("熊熊画集").Length!=1 ||
               store.Photos("小猫").Length!=2)
                throw new Exception("Batch move failed");
            string moved=store.Photos("小猫").Single(x =>
                File.Exists(x+".frame-edit"));
            if(!store.IsFavorite("小猫",moved) || File.Exists(first))
                throw new Exception("Move lost edit/favorite or kept source");
            store.RenameAlbum("小猫","旅行照片");
            string renamed=store.Photos("旅行照片").Single(x =>
                File.Exists(x+".frame-edit"));
            if(!store.IsFavorite("旅行照片",renamed))
                throw new Exception("Album rename lost favorite state");
        } finally {
            if(Directory.Exists(root)) Directory.Delete(root,true);
        }
    }

    static void CheckGalleryActions()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "DougLongActions" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source.png");
        try
        {
            Directory.CreateDirectory(root);
            using (var image = new Bitmap(8, 8)) image.Save(source);
            var store = new GalleryStore(Path.Combine(root, "albums"));
            store.CreateAlbum("第二画集");
            store.Import(GalleryStore.DefaultAlbum, new[] { source, source });
            string[] files = store.Photos(GalleryStore.DefaultAlbum);
            store.SetFavorite(GalleryStore.DefaultAlbum, files[0], true);
            if (!store.IsFavorite(GalleryStore.DefaultAlbum, files[0]) ||
                store.Photos(GalleryStore.DefaultAlbum).Length != 2)
                throw new Exception("Favorite state failed");
            store.Reorder(GalleryStore.DefaultAlbum, files[1], files[0]);
            if (store.Photos(GalleryStore.DefaultAlbum)[0] != files[1])
                throw new Exception("Drag order was not saved");
            store.CopyToAlbum(GalleryStore.DefaultAlbum, files[0], "第二画集");
            if (store.Photos("第二画集").Length != 1)
                throw new Exception("Photo was not added to another album");
            store.DeletePhoto(GalleryStore.DefaultAlbum, files[0]);
            if (store.Photos(GalleryStore.DefaultAlbum).Length != 1)
                throw new Exception("Photo delete failed");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static void CheckLegacyAlbum()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "DougLongGalleryCheck" + Guid.NewGuid().ToString("N"));
        string legacy = Path.Combine(root, "我的相册");
        Directory.CreateDirectory(legacy);
        string oldPhoto = Path.Combine(legacy, "old.png");
        try
        {
            using (var image = new Bitmap(8, 8)) image.Save(oldPhoto);
            var store = new GalleryStore(root);
            if (store.Albums()[0] != GalleryStore.FavoriteAlbum ||
                !store.Albums().Contains(GalleryStore.DefaultAlbum) ||
                store.Albums().Contains("我的相册"))
                throw new Exception("Legacy default collection is visible");
            if (!store.Photos(GalleryStore.DefaultAlbum).Contains(oldPhoto))
                throw new Exception("Legacy photo disappeared");
            store.Import(GalleryStore.DefaultAlbum, new[] { oldPhoto });
            if (store.Photos(GalleryStore.DefaultAlbum).Length != 2)
                throw new Exception("Import did not preserve legacy photo");
        }
        finally
        {
            string fullRoot = Path.GetFullPath(root);
            string temp = Path.GetFullPath(Path.GetTempPath());
            if (!fullRoot.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Unsafe test cleanup path");
            if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, true);
        }
    }

    static void CheckImport()
    {
        var store = new GalleryStore();
        string name = "CodexGalleryCheck" + Guid.NewGuid().ToString("N");
        string source = Path.Combine(Path.GetTempPath(), name + ".png");
        try
        {
            using (var image = new Bitmap(8, 8)) image.Save(source);
            store.CreateAlbum(name);
            if (store.Import(name, new[] { source, source }) != 2)
                throw new Exception("Unexpected import count");
            string[] files = store.Photos(name);
            if (files.Length != 2 || files[0] == files[1])
                throw new Exception("Duplicate import overwrote a photo");
            foreach (string file in files)
                using (var image = Image.FromFile(file))
                    if (image.Width != 8) throw new Exception("Imported image changed");
        }
        finally
        {
            if (File.Exists(source)) File.Delete(source);
            string folder = Path.Combine(store.Root, name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    static void CheckWifiScanParser()
    {
        string chinese = BitConverter.ToString(Encoding.UTF8.GetBytes("客厅")).Replace("-", "");
        string response = "other log\r\nWIFI SCAN BEGIN\r\n" +
            "WIFI AP " + chinese + ":-62:1\r\n" +
            "WIFI AP 4775657374:-70:0\r\n" +
            "WIFI AP 20414220:-80:1\r\n" +
            "WIFI AP " + chinese + ":-45:1\r\n" +
            "WIFI AP invalid:-30:1\r\nWIFI SCAN END\r\n";
        WifiNetwork[] found = WifiProvisioner.ParseScanResponse(response);
        if (found.Length != 3 || found[0].Name != "客厅" || found[0].Rssi != -45 ||
            !found[0].RequiresPassword || found[1].Name != "Guest" ||
            found[1].RequiresPassword || found[2].Name != " AB ")
            throw new Exception("Wi-Fi scan response parsed incorrectly");
        if (WifiProvisioner.ParseScanResponse(response.Replace("\r\n", "\r\r\n")).Length != 3)
            throw new Exception("USB console line endings hid the Wi-Fi networks");
        bool incomplete = false;
        try { WifiProvisioner.ParseScanResponse("WIFI SCAN BEGIN"); }
        catch (FormatException) { incomplete = true; }
        if (!incomplete) throw new Exception("Incomplete Wi-Fi scan accepted");
        bool invalid = false;
        try { WifiProvisioner.Configure("", "", ""); }
        catch (ArgumentException) { invalid = true; }
        if (!invalid) throw new Exception("Invalid Wi-Fi credentials accepted");
    }
}
