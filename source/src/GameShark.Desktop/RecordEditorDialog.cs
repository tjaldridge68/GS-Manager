using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
namespace GameShark.Desktop;

// Only the explicit Save/Create button commits. Validation errors leave the editor open.
internal static class RecordEditorDialog
{
    public static async Task<bool> Show(Control control,string title,string? initialName,string? initialCode,string? gameContext,Action<string,string> commit)
    {
        if(TopLevel.GetTopLevel(control) is not Window owner)return false;
        bool isCheat=initialCode is not null;
        bool creating=initialName is null;
        int maxName=isCheat?12:16;
        var dialog=new Window{Title=title,Width=440,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
        var name=new TextBox{Text=initialName??"",MaxLength=maxName,Watermark=isCheat?"Cheat name":"Game name"};
        var code=new TextBox{Text=initialCode??"",MaxLength=8,Watermark="Eight hexadecimal digits"};
        var error=new TextBlock{IsVisible=false,Foreground=new SolidColorBrush(Color.Parse("#FFC46C")),TextWrapping=TextWrapping.Wrap};
        var save=new Button{Content=creating?"Create":"Save changes",IsDefault=true};
        var cancel=new Button{Content="Cancel",IsCancel=true};
        bool committed=false;
        save.Click+=(_,_)=>{
            if(committed)return;
            try{commit(name.Text??"",isCheat?code.Text??"":"");}
            catch(Exception ex){error.Text=ex.Message;error.IsVisible=true;return;}
            committed=true;dialog.Close(true);
        };
        cancel.Click+=(_,_)=>dialog.Close(false);
        var fields=new StackPanel{Margin=new Thickness(18),Spacing=12};
        if(isCheat)fields.Children.Add(new TextBlock{Text="Game: "+gameContext,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap});
        fields.Children.Add(new StackPanel{Spacing=5,Children={new TextBlock{Text=isCheat?"Cheat name (up to 12 characters)":"Game name (up to 16 characters)"},name}});
        if(isCheat)fields.Children.Add(new StackPanel{Spacing=5,Children={new TextBlock{Text="Cheat code (8 hexadecimal digits)"},code}});
        fields.Children.Add(error);
        fields.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={save,cancel}});
        dialog.Content=fields;
        dialog.Opened+=(_,_)=>{name.Focus();name.SelectAll();};
        return await dialog.ShowDialog<bool>(owner);
    }
}
