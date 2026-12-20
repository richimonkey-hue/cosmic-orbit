using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private int activeDownloads; private WrapPanel collectionTiles;
        private TextBox collectionSearch;
        private CheckBox collectionFavorites;
        private TextBlock collectionStatus;
        private FileInfo[] collectionFiles=new FileInfo[0];
        private readonly HashSet<string> favorites=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int collectionLimit=12;
        private Button collectionMore;
        private static string FavoritesFile { get { return Path.Combine(Program.DataFolder,"favorites.txt"); } }
        private Grid CollectionPage()
        {
            try{if(File.Exists(FavoritesFile))foreach(string path in File.ReadAllLines(FavoritesFile))favorites.Add(path);}
            catch(IOException ex){Log("Favorites: "+ex.Message);}
            var page=new Grid();
            page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());
            var header=new DockPanel();
            header.Children.Add(Stack(Text("Little things. Big possibilities.",30),Gap(6),Text("Local STL and 3MF files from your watched folder.",16,Muted)));
            collectionSearch=new TextBox{MinHeight=48,Margin=new Thickness(0,18,0,0),ToolTip="Search your downloaded models"};
            collectionSearch.TextChanged+=delegate{collectionLimit=12;RenderCollection();};
            collectionFavorites=new CheckBox{Content="♥ Favorites only",Margin=new Thickness(0,6,16,6)};
            collectionFavorites.Checked+=delegate{collectionLimit=12;RenderCollection();};
            collectionFavorites.Unchecked+=delegate{collectionLimit=12;RenderCollection();};
            var actions=new WrapPanel();
            actions.Children.Add(collectionFavorites);
            actions.Children.Add(Button("Import ZIP…",async delegate{
                var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Model archive (*.zip)|*.zip"};
                if(dialog.ShowDialog(this)!=true)return;
                activeDownloads++;
                try{
                    collectionStatus.Text="Importing archive…";
                    await System.Threading.Tasks.Task.Run(()=>ModelLibrary.ImportDownload(dialog.FileName,Path.GetFileName(dialog.FileName),new ModelOrigin()));
                    listing=null;await RefreshGallery();
                }
                catch(Exception ex){Fail(ex);}
                finally{activeDownloads--;}
            }));
            actions.Children.Add(Button("Choose watched folder…",ChooseGalleryFolder));
            var folder=Button("Open model folder",delegate{Directory.CreateDirectory(ModelLibrary.Root);System.Diagnostics.Process.Start("explorer.exe",Quote(ModelLibrary.Root));});
            folder.Margin=new Thickness(8,0,0,0);actions.Children.Add(folder);
            collectionStatus=Text("Your collection is loading…",13,Muted);
            page.Children.Add(Stack(header,Text("Search your collection",13,Muted),collectionSearch,actions,collectionStatus,Gap(14)));
            collectionTiles=new WrapPanel();
            collectionMore=Button("Show more models",delegate{collectionLimit+=12;RenderCollection();});
            var grid=Stack(collectionTiles,Gap(16),collectionMore);
            var scroll=new ScrollViewer{Content=grid,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly};
            Grid.SetRow(scroll,1);page.Children.Add(scroll);
            return page;
        }
        private void RenderCollection()
        {
            if(collectionTiles==null)return;
            string query=collectionSearch.Text.Trim();
            var filtered=collectionFiles.Where(f=>(query.Length==0||f.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)&&
                (collectionFavorites.IsChecked!=true||favorites.Contains(f.FullName))).ToArray();
            collectionTiles.Children.Clear();
            foreach(var file in filtered.Take(collectionLimit))
            {
                var picture=new Image{Height=166,Width=222,Stretch=Stretch.Uniform,DataContext=file,Margin=new Thickness(12)};
                picture.Loaded+=LoadTileImage;
                var photo=new Grid{Height=190,Width=246,Background=ColorBrush("#101823")};
                photo.Children.Add(new TextBlock{Text=file.Extension.ToUpperInvariant().TrimStart('.'),Foreground=ColorBrush("#8192A8"),
                    FontSize=32,FontWeight=FontWeights.Light,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
                picture.ImageFailed+=delegate{picture.Source=null;};
                photo.Children.Add(picture);photo.Clip=new RectangleGeometry(new Rect(0,0,246,190),12,12);
                var open=Button("",async delegate{await LoadModelAsync(file.FullName);});
                open.Padding=new Thickness(0);open.Content=photo;open.ToolTip="Preview "+file.Name;
                var name=Text(Path.GetFileNameWithoutExtension(file.Name).Replace('_',' '),16);
                name.Height=48;name.FontWeight=FontWeights.SemiBold;name.TextTrimming=TextTrimming.CharacterEllipsis;
                var favorite=Button(favorites.Contains(file.FullName)?"♥ Saved":"♡ Save",delegate{ToggleFavorite(file.FullName);});
                favorite.FontSize=14;favorite.Padding=new Thickness(12,6,12,6);
                var preview=Button("Preview →",async delegate{await LoadModelAsync(file.FullName);},true);
                preview.FontSize=14;preview.Padding=new Thickness(12,6,12,6);preview.Margin=new Thickness(8,0,0,0);
                var buttons=new WrapPanel();buttons.Children.Add(favorite);buttons.Children.Add(preview);
                var details=Stack(name,Gap(8),buttons);details.Margin=new Thickness(14,12,14,10);
                var card=new Border{CornerRadius=new CornerRadius(16),BorderBrush=Line,BorderThickness=new Thickness(1),Background=Panel,
                    Margin=new Thickness(0,0,16,18),Width=248,Child=Stack(open,details)};
                collectionTiles.Children.Add(card);
            }
            collectionMore.Visibility=filtered.Length>collectionLimit?Visibility.Visible:Visibility.Collapsed;
            collectionStatus.Text=filtered.Length==0?
                (collectionFavorites.IsChecked==true?"Tap a heart on a model to save it here.":"Place STL/3MF files in your watched folder."):
                filtered.Length+" models · tap a picture to preview and prepare";
        }
        private void ToggleFavorite(string path)
        {
            bool existed=favorites.Contains(path);
            if(existed)favorites.Remove(path);else favorites.Add(path);
            try
            {
                string temp=FavoritesFile+".tmp";
                File.WriteAllLines(temp,favorites.ToArray());
                if(File.Exists(FavoritesFile))File.Replace(temp,FavoritesFile,null);else File.Move(temp,FavoritesFile);
            }
            catch(Exception ex){if(existed)favorites.Add(path);else favorites.Remove(path);Fail(ex);}
            RenderCollection();
        }
    }
}
