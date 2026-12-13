using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using GameShark.Library;
namespace GameShark.Desktop;

// One persistent skin library pane, hosted by MainWindow rather than a modal window.
internal sealed class SkinPane:UserControl {
    readonly string folder;
    readonly Window owner;
    readonly Func<Window,byte[],Task<string>> applySkin;
    readonly Func<bool> canManage;
    readonly ListBox list=new(){MinHeight=0};
    readonly Image image=new(){Width=320,Height=288,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly Button import=new(){Content="Import .skn"},delete=new(){Content="Delete skin"},apply=new(){Content="Apply selected skin to cartridge"};
    string[] files=[];
    WriteableBitmap? bitmap;
    bool busy,applying;
    public bool IsBusy=>busy;
    public bool IsEditing=>busy&&!applying;
    public event Action? BusyChanged;

    public SkinPane(Window owner,string folder,Func<Window,byte[],Task<string>> applySkin,Func<bool> canManage){
        this.owner=owner;this.folder=folder;this.applySkin=applySkin;this.canManage=canManage;
        RenderOptions.SetBitmapInterpolationMode(image,BitmapInterpolationMode.None);
        import.Click+=async(_,_)=>await Run(false,Import);
        delete.Click+=async(_,_)=>await Run(false,Delete);
        apply.Click+=async(_,_)=>await Run(true,Apply);
        list.SelectionChanged+=(_,_)=>{Preview();UpdateButtons();};
        var left=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=9};
        left.Children.Add(new TextBlock{Text="SKIN LIBRARY",FontSize=18,FontWeight=FontWeight.Bold});
        Grid.SetRow(list,1);left.Children.Add(list);
        var buttons=new WrapPanel{Children={import,delete}};Grid.SetRow(buttons,2);left.Children.Add(buttons);
        var detail=new StackPanel{Spacing=12,Children={new TextBlock{Text="SKIN PREVIEW",FontSize=18,FontWeight=FontWeight.Bold},image,status,apply,new TextBlock{Text="Background preview only (160×144). All six unmodified original skins can be applied. Other skins are preview-only. Confirm the displayed skin after each transfer; there is no skin backup or flash readback.",TextWrapping=TextWrapping.Wrap},new TextBlock{Text="PC skin folder: "+folder,FontSize=11,TextWrapping=TextWrapping.Wrap}}};
        var detailScroll=new ScrollViewer{Content=detail,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,AllowAutoHide=false};
        var split=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=14,Margin=new Thickness(0,8,0,8)};
        split.Children.Add(Panel(left));var right=Panel(detailScroll);Grid.SetColumn(right,1);split.Children.Add(right);Content=split;
        try{Refresh(null);}catch(Exception e){status.Text="Skin library unavailable: "+e.Message;UpdateButtons();}
    }
    static Border Panel(Control content)=>new(){Child=content,Background=new SolidColorBrush(Color.Parse("#D9101735")),BorderBrush=new SolidColorBrush(Color.Parse("#6263A5")),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(14)};
    void UpdateButtons(){bool selected=list.SelectedIndex>=0&&list.SelectedIndex<files.Length;import.IsEnabled=!busy;list.IsEnabled=!busy;delete.IsEnabled=!busy&&selected;apply.IsEnabled=!busy&&selected&&bitmap is not null;}
    async Task Run(bool transfer,Func<Task> action){
        if(busy)return;
        if(!canManage()){status.Text="Finish the current operation or firmware check first.";return;}
        applying=transfer;busy=true;UpdateButtons();BusyChanged?.Invoke();
        try{await action();}catch(Exception e){status.Text=e.Message;}
        finally{applying=false;busy=false;UpdateButtons();BusyChanged?.Invoke();}
    }
    async Task Apply(){int i=list.SelectedIndex;if(i<0||i>=files.Length){status.Text="Select an original skin.";return;}
        status.Text="Preparing one skin transfer; follow readiness prompt.";
        if(new FileInfo(files[i]).Length>ThemeSkin.MaxSize)throw new InvalidDataException("Skin file too large.");
        status.Text=await applySkin(owner,File.ReadAllBytes(files[i]));
    }
    async Task Import(){
        var chosen=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Import original GameShark skin",AllowMultiple=false,FileTypeFilter=new[]{new FilePickerFileType("GameShark skin"){Patterns=new[]{"*.skn"}}}});if(chosen.Count==0)return;
        await using var stream=await chosen[0].OpenReadAsync();var bytes=new byte[ThemeSkin.MaxSize+1];int read=0;while(read<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(read));if(n==0)break;read+=n;}
        var data=bytes[..read];_=ThemeSkin.Render(data);string name=Path.GetFileName(chosen[0].Name);if(!name.EndsWith(".skn",StringComparison.OrdinalIgnoreCase)||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("Invalid skin filename.");
        Directory.CreateDirectory(folder);string dest=Path.Combine(folder,name);using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(data);output.Flush(true);}Refresh(dest);status.Text="Imported "+name+"; no cartridge changes.";
    }
    async Task Delete(){int i=list.SelectedIndex;if(i<0||i>=files.Length)return;string path=files[i];if(await ConflictDialog.Confirm(owner,"Delete "+Path.GetFileName(path)+" from the PC skins folder? This does not change the installed cartridge skin.","Delete","Delete local skin")){File.Delete(path);Refresh(null);}}
    void Refresh(string? selected){Directory.CreateDirectory(folder);files=Directory.GetFiles(folder).Where(x=>x.EndsWith(".skn",StringComparison.OrdinalIgnoreCase)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();list.ItemsSource=files.Select(Path.GetFileName).ToArray();list.SelectedIndex=selected is null?(files.Length==0?-1:0):Array.IndexOf(files,selected);Preview();UpdateButtons();}
    public void DisposePreview(){image.Source=null;bitmap?.Dispose();bitmap=null;}
    void Preview(){DisposePreview();int i=list.SelectedIndex;if(i<0||i>=files.Length){status.Text="Import an SKN file to preview its background.";return;}try{
        if(new FileInfo(files[i]).Length>ThemeSkin.MaxSize)throw new InvalidDataException("Skin file too large.");var bytes=ThemeSkin.Render(File.ReadAllBytes(files[i]));bitmap=new WriteableBitmap(new PixelSize(160,144),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Opaque);
        using(var frame=bitmap.Lock()){byte[] row=new byte[640];for(int y=0;y<144;y++){for(int x=0;x<160;x++){int p=(y*160+x)*3;row[x*4]=bytes[p+2];row[x*4+1]=bytes[p+1];row[x*4+2]=bytes[p];row[x*4+3]=255;}Marshal.Copy(row,0,IntPtr.Add(frame.Address,y*frame.RowBytes),row.Length);}}image.Source=bitmap;status.Text=Path.GetFileName(files[i])+" — 160×144 background";
    }catch(Exception e){DisposePreview();status.Text=e.Message;}}
}
