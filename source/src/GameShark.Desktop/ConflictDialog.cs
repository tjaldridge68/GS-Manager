using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
namespace GameShark.Desktop;
internal static class ConflictDialog
{
    public static async Task Notice(Control control,string message)
    {
        if((control as Window??TopLevel.GetTopLevel(control) as Window) is not Window owner)return;
        var dialog=new Window{Title="Cartridge transfer unavailable",Width=520,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
        var ok=new Button{Content="OK",HorizontalAlignment=HorizontalAlignment.Right};ok.Click+=(_,_)=>dialog.Close();
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=12};body.Children.Add(new MainWindow.WarningIcon());
        var description=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap};Grid.SetColumn(description,1);body.Children.Add(description);
        dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=16,Children={body,ok}};
        await dialog.ShowDialog(owner);
    }
    public static async Task<bool> Confirm(Control control,string message,string accept,string title="Review database change",string reject="Keep existing / Cancel")
    {
        if((control as Window??TopLevel.GetTopLevel(control) as Window) is not Window owner)return false;
        var dialog=new Window{Title=title,Width=520,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
        Button Choice(string text,bool result){var b=new Button{Content=text};b.Click+=(_,_)=>dialog.Close(result);return b;}
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=12};body.Children.Add(new MainWindow.WarningIcon());
        var description=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(description,1);body.Children.Add(description);
        dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=16,Children={body,new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={Choice(accept,true),Choice(reject,false)}}}};
        return await dialog.ShowDialog<bool>(owner);
    }
}
