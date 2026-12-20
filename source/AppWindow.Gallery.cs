using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media;
using System.Windows.Markup;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private string galleryFolder;
        private ListBox galleryList;
        private TextBlock galleryHint;
        private DispatcherTimer galleryTimer;
        private bool scanning;
        private string listing;
        private bool updatingList;
        private readonly SemaphoreSlim thumbnailSlots=new SemaphoreSlim(1);
        private readonly Dictionary<string,ImageSource> thumbnails=new Dictionary<string,ImageSource>();
        private string importedTemp;
        private Button galleryPrint;
        private static string FolderSetting { get { return Path.Combine(Program.DataFolder,"gallery-folder.txt"); } }
        internal static bool IsModel(string path)
        {
            return ModelLibrary.IsModel(path);
        }
        private FrameworkElement Gallery()
        {
            galleryFolder = ModelLibrary.Root;
            try{if (File.Exists(FolderSetting)) galleryFolder = File.ReadAllText(FolderSetting);}catch(IOException){}
            var header = new DockPanel();
            var choose = Button("Choose folder…", ChooseGalleryFolder);
            DockPanel.SetDock(choose,Dock.Right); header.Children.Add(choose);
            header.Children.Add(Text("Model gallery",24));
            galleryHint = Text(galleryFolder,12,Muted);
            galleryList = new ListBox { Height=85, Background=ColorBrush("#171E2A"), Foreground=Ink, BorderThickness=new Thickness(0) };
            galleryList.ItemsPanel=(ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><VirtualizingStackPanel Orientation='Horizontal'/></ItemsPanelTemplate>");
            ScrollViewer.SetHorizontalScrollBarVisibility(galleryList,ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(galleryList,ScrollBarVisibility.Disabled);
            var tile=new FrameworkElementFactory(typeof(StackPanel));
            tile.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            tile.SetValue(FrameworkElement.WidthProperty,186.0);
            tile.SetValue(FrameworkElement.HeightProperty,55.0);
            tile.SetValue(FrameworkElement.MarginProperty,new Thickness(6,2,6,2));
            var icon=new FrameworkElementFactory(typeof(Image));
            icon.SetValue(FrameworkElement.WidthProperty,48.0);
            icon.SetValue(FrameworkElement.MarginProperty,new Thickness(0,2,9,2));
            icon.AddHandler(FrameworkElement.LoadedEvent,new RoutedEventHandler(LoadTileImage));
            tile.AppendChild(icon);
            var lines=new FrameworkElementFactory(typeof(StackPanel));
            lines.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            var type=new FrameworkElementFactory(typeof(TextBlock));
            type.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Extension"));
            type.SetValue(TextBlock.ForegroundProperty,Amber);type.SetValue(TextBlock.FontSizeProperty,11.0);
            lines.AppendChild(type);
            var name=new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Name"));
            name.SetValue(FrameworkElement.WidthProperty,124.0);
            name.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            lines.AppendChild(name);tile.AppendChild(lines);
            galleryList.ItemTemplate=new DataTemplate { VisualTree=tile };
            galleryList.SelectionChanged += async delegate {
                var selected = galleryList.SelectedItem as FileInfo;
                if (!updatingList && selected != null) await LoadModelAsync(selected.FullName);
            };
            galleryTimer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(15) };
            galleryTimer.Tick += async delegate { if(IsActive && WindowState!=WindowState.Minimized && (activePage==0||activePage==5)) await RefreshGallery(); };
            
            Closed += delegate { galleryTimer.Stop(); DeleteTemp(importedTemp); };
            return Stack(header,galleryHint,Gap(4),galleryList,Gap(10));
        }
        private async void LoadTileImage(object sender,RoutedEventArgs args)
        {
            var image=(Image)sender;
            var file=image.DataContext as FileInfo;
            image.Source=null;
            if(file==null)return;
            string key=file.FullName+"|"+file.LastWriteTimeUtc.Ticks+"|"+file.Length;
            await thumbnailSlots.WaitAsync();
            try
            {
                if(!image.IsLoaded||image.DataContext!=file)return;
                ImageSource source;
                if(!thumbnails.TryGetValue(key,out source))
                {
                    source=await Task.Run(()=>GalleryThumbnail.Create(file));
                    if(thumbnails.Count>=12)thumbnails.Clear();
                    thumbnails[key]=source;
                }
                if(image.DataContext==file){image.Source=source;if(source!=null&&image.Parent is Grid){var grid=(Grid)image.Parent;if(grid.Children.Count>0&&grid.Children[0] is TextBlock)grid.Children[0].Visibility=Visibility.Collapsed;}}
            }
            catch(Exception){ /* A preview is optional. The model importer reports file errors. */ }
            finally{thumbnailSlots.Release();}
        }
        private async void ChooseGalleryFolder()
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description="Watch this folder for STL and 3MF models", SelectedPath=galleryFolder })
            {
                if (dialog.ShowDialog()!=Forms.DialogResult.OK) return;
                File.WriteAllText(FolderSetting,dialog.SelectedPath);
                galleryFolder=dialog.SelectedPath; listing=null; galleryList.ItemsSource=null;
                await RefreshGallery();
            }
        }
        private async Task RefreshGallery()
        {
            if (scanning || loading || slicing) return;
            string folder=galleryFolder;
            scanning=true;
            try
            {
                var files=await Task.Run(delegate{
                    var watched=!String.Equals(folder,ModelLibrary.Root,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(folder)?new DirectoryInfo(folder).EnumerateFiles():Enumerable.Empty<FileInfo>();
                    var downloaded=Directory.Exists(ModelLibrary.Root)?new DirectoryInfo(ModelLibrary.Root).EnumerateFiles("*",SearchOption.AllDirectories):Enumerable.Empty<FileInfo>();
                    return watched.Concat(downloaded).Where(f=>IsModel(f.Name)&&f.Length>0&&f.LastWriteTimeUtc<DateTime.UtcNow.AddSeconds(-2))
                        .GroupBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).Select(g=>g.First())
                        .OrderByDescending(f=>f.LastWriteTimeUtc).ThenBy(f=>f.Name).ToArray();
                });
                if (folder!=galleryFolder) return;
                string key=String.Join("\n",files.Select(f=>f.FullName+"|"+f.Length+"|"+f.LastWriteTimeUtc.Ticks));
                if (key==listing) return;
                listing=key;collectionFiles=files;if(activePage==5)RenderCollection();
                var previous=galleryList.SelectedItem as FileInfo;
                updatingList=true;
                try
                {
                    galleryList.ItemsSource=files;
                    if(previous!=null)galleryList.SelectedItem=files.FirstOrDefault(f=>f.FullName==previous.FullName);
                }
                finally{updatingList=false;}
                galleryHint.Text=folder+"  ·  "+(files.Length==0?"Waiting for STL or 3MF files":files.Length+" models · select to preview");
            }
            catch(Exception ex){galleryHint.Text="Gallery unavailable: "+ex.Message; listing=null;}
            finally{scanning=false;}
        }
        private static void DeleteTemp(string path)
        {
            if (path!=null) try { File.Delete(path); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }
}
