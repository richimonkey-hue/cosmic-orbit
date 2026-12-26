using System;
using System.Windows;
using System.Windows.Controls;
namespace PrintDesk {
 public sealed partial class AppWindow {
  private TextBlock cameraHint;
  private Grid WelcomePage(){
   var page=new Grid();
   var stack=Stack(Text("COSMICMONKEYDESIGNS    /    COMMUNITY BETA 3   /   LIGHTWEIGHT",12,Amber),Gap(10),
    Text("What would you like to do?",30,Ink),Gap(8),
    Text("You can try a webcam or open a model before connecting your printer.",15,Muted),Gap(20));
   Action<string,TextBlock,Action> add=delegate(string label,TextBlock hint,Action action){
     var row=new Grid();
     row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(184)});
     row.ColumnDefinitions.Add(new ColumnDefinition());
     var button=Button(label,action,label=="Set up camera");button.MinHeight=52;
     row.Children.Add(button);Grid.SetColumn(hint,1);hint.VerticalAlignment=VerticalAlignment.Center;
     hint.Margin=new Thickness(20,0,0,0);row.Children.Add(hint);
     stack.Children.Add(Card(row,new Thickness(16)));stack.Children.Add(Gap(12));
   };
   cameraHint=Text("Find your webcam and preview the print bed. The camera stays off until you start it.",14,Muted);
   add("Set up camera",cameraHint,delegate{ShowPage(2);});
   add("Open a model",Text("Choose an STL or 3MF file, or drop it anywhere in the window.",14,Muted),
    async delegate{var file=new Microsoft.Win32.OpenFileDialog{Filter="Print models (*.stl;*.3mf)|*.stl;*.3mf",Title="Choose a model"};if(file.ShowDialog(this)==true)await LoadModelAsync(file.FileName);});
   add("Printer USB",Text("Orbit checks for an idle Ender-3 V3 SE by USB. Manage automatic or manual connections here.",14,Muted),delegate{ShowPage(1);RefreshPorts();});
   stack.Children.Add(Gap(6));
   stack.Children.Add(Text(String.IsNullOrEmpty(slicer.EnginePath)?"Want to slice? Install Creality Print 7.3 in its default folder, then restart Cosmic Orbit.":"Creality Print 7.3 detected. Check the nozzle and material before slicing.",14,Amber));
   stack.Children.Add(Gap(10));stack.Children.Add(Text("Keep this PC awake during USB prints and supervise your printer.",13,Muted));
   page.Children.Add(new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});return page;
  }
 }
}
