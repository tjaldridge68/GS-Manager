using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
namespace GameShark.Desktop;
internal static class Program
{
    [STAThread] public static void Main(string[] args){
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSharkOnline");Directory.CreateDirectory(root);
        FileStream lease;try{lease=new FileStream(Path.Combine(root,"manager_session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}catch(IOException){Console.Error.WriteLine("Another GS Manager session is open. Close it before starting a new one.");return;}
        using(lease)AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}
public sealed class App:Application
{
    public override void Initialize()=>Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted(){if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)d.MainWindow=new MainWindow();base.OnFrameworkInitializationCompleted();}
}
