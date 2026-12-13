using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using GameShark.Library;
namespace GameShark.Desktop;

// PC-only master library; the existing cartridge workspace remains the sole owner of Last/Pending.
public sealed class MasterPane:UserControl
{
    private readonly MasterLibrary store;
    private readonly Action<string> report;
    private readonly ListBox games=new(),cheats=new();
    private readonly TextBox search=new(){Watermark="Search games"};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap},detail=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Func<WorkspaceComparison> compare; private readonly Action changed; private WorkspaceComparison view=null!;private MasterGame[] shown=[];private MasterCheat[] shownCheats=[];private bool refreshing;
    public bool IsBusy{get;private set;}
    public event Action? BusyChanged;
    public MasterPane(MasterLibrary store,Action<string> report,Func<Task<byte[]?>> pick,Func<WorkspaceComparison> compare,Action changed,Func<string,string?,Task> transfer,CheatCollections legacy)
    {
        this.store=store;this.report=report;this.compare=compare;this.changed=changed;
        Button Act(string text,Action action){var b=new Button{Content=text};b.Click+=(_,_)=>Safe(action);return b;}
        Button AsyncAct(string text,Func<Task> action){var b=new Button{Content=text};b.Click+=async(_,_)=>{if(IsBusy)return;IsBusy=true;BusyChanged?.Invoke();try{await action();}catch(Exception e){report("ERROR: "+e.Message);}finally{IsBusy=false;BusyChanged?.Invoke();}};return b;}
        var top=new StackPanel{Spacing=6,Children={new TextBlock{Text="PC DATABASE • PERMANENT LIBRARY",FontSize=18,FontWeight=FontWeight.Bold},new TextBlock{Text="Keep all games here, independent of cartridge capacity. Handheld icons reflect the shared pending cartridge. Imported records can be staged after a fresh physical read. Newly authored games and cheats stage inactive/off defaults; PC native metadata remains unverified until copied back after verified synchronization.",TextWrapping=TextWrapping.Wrap},new WrapPanel{Children={AsyncAct("Import native database",async()=>{var bytes=await pick();if(bytes is null)return;store.Import(bytes);Update();report("PC Database import complete; original bytes unchanged.");}),Act("Refresh library",()=>Reload(Game()?.Id,Cheat()?.Id))}},summary}};
        var left=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=6};
        var right=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto,Auto"),RowSpacing=6};
        void Put(Grid grid,Control child,int row){Grid.SetRow(child,row);grid.Children.Add(child);}
        Put(left,new TextBlock{Text="Games"},0);Put(left,search,1);Put(left,games,2);
        Put(left,new WrapPanel{Children={AsyncAct("New game",NewGame),AsyncAct("Edit game",EditGame),AsyncAct("Delete game",async()=>{var g=RequireGame();if(await Confirm("Delete "+g.Name+" and its cheats from the PC Database? Existing collections and cartridge draft are unchanged.")){store.DeleteGame(g.Id);Update();}}),AsyncAct("Add game to cartridge",async()=>await transfer(RequireGame().Id,null))}},3);
        Put(right,new TextBlock{Text="Cheats for selected game"},0);Put(right,cheats,1);Put(right,detail,2);
        Put(right,new WrapPanel{Children={AsyncAct("New cheat",NewCheat),AsyncAct("Edit cheat",EditCheat),AsyncAct("Copy cheat to cartridge",async()=>await transfer(RequireGame().Id,RequireCheat().Id)),AsyncAct("Delete cheat",async()=>{var g=RequireGame();var c=RequireCheat();if(await Confirm("Delete "+c.Name+" from the PC Database?")){store.DeleteCheat(g.Id,c.Id);Update(g.Id);}})}},3);
        Border Panel(Control child)=>new(){Child=child,Padding=new Thickness(12),Background=new SolidColorBrush(Color.Parse("#D9101735")),BorderBrush=new SolidColorBrush(Color.Parse("#6263A5")),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10)};
        var split=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};split.Children.Add(Panel(left));var rp=Panel(right);Grid.SetColumn(rp,1);split.Children.Add(rp);
        var oldCollections=legacy.List();var oldPicker=new ComboBox{ItemsSource=oldCollections.Select(x=>x.Name).ToArray(),SelectedIndex=oldCollections.Length>0?0:-1};
        var bottom=new StackPanel{Spacing=5,Children={CheatPane.Legend(),new TextBlock{Text="Optional migration of an older saved PC collection (not a cartridge readback)."},new WrapPanel{Children={oldPicker,Act("Import selected older collection into PC Database",()=>{if(oldPicker.SelectedIndex<0)throw new InvalidOperationException("Select an older collection.");store.Import(legacy.Load(oldCollections[oldPicker.SelectedIndex].Id).Working);Update();report("Older collection imported; original retained.");})}}}};
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=8,Margin=new Thickness(0,8,0,8)};Put(layout,top,0);Put(layout,split,1);Put(layout,bottom,2);Content=layout;
        games.SelectionChanged+=(_,_)=>{if(!refreshing)Safe(()=>ShowGame());};cheats.SelectionChanged+=(_,_)=>{if(!refreshing)Safe(ShowCheat);};search.TextChanged+=(_,_)=>Safe(()=>Reload(Game()?.Id));Reload();
    }
    private void Safe(Action a){if(IsBusy)return;try{a();}catch(Exception e){report("ERROR: "+e.Message);}}
    private MasterGame? Game()=>games.SelectedIndex>=0&&games.SelectedIndex<shown.Length?shown[games.SelectedIndex]:null;
    private MasterCheat? Cheat()=>cheats.SelectedIndex>=0&&cheats.SelectedIndex<shownCheats.Length?shownCheats[cheats.SelectedIndex]:null;
    private MasterGame RequireGame()=>Game()??throw new InvalidOperationException("Select a game.");
    private MasterCheat RequireCheat()=>Cheat()??throw new InvalidOperationException("Select a cheat.");
    private void Update(string? game=null,string? cheat=null){Reload(game,cheat);changed();}
    public void RefreshPresence()=>Reload(Game()?.Id,Cheat()?.Id);
    public void Reload(string? game=null,string? cheat=null){refreshing=true;try{view=compare();var all=store.List();shown=all.Where(g=>g.Name.Contains(search.Text??"",StringComparison.OrdinalIgnoreCase)).OrderBy(g=>g.Name,StringComparer.OrdinalIgnoreCase).ToArray();games.ItemsSource=shown.Select(g=>{var r=view.Games.Single(x=>x.Pc?.Id==g.Id);return CheatPane.Row(g.Name+" | "+g.Cheats.Length+" cheats",true,r.Cart is not null,r.Different,r.Review,false,view.Ready);}).ToArray();int idx=Array.FindIndex(shown,g=>g.Id==game);games.SelectedIndex=idx>=0?idx:shown.Length>0?0:-1;summary.Text=$"PC Database: {all.Length} games / {all.Sum(g=>g.Cheats.Length)} cheats | "+(view.Ready?"Comparing pending cartridge":"Cartridge unknown — read the physical cartridge in Hardware");}finally{refreshing=false;}ShowGame(cheat);}
    private void ShowGame(string? selected=null){refreshing=true;try{var g=Game();shownCheats=g?.Cheats??[];var r=g is null?null:view.Games.Single(x=>x.Pc?.Id==g.Id);var rows=r is null?Array.Empty<WorkspaceCheat>():view.Cheats(r).ToArray();cheats.ItemsSource=shownCheats.Select(c=>{var cr=rows.Single(x=>x.Pc?.Id==c.Id);return CheatPane.Row(c.Name+" | "+c.Code,true,cr.Cart is not null,cr.Different,cr.Review,cr.DuplicateName,view.Ready);}).ToArray();int idx=Array.FindIndex(shownCheats,c=>c.Id==selected);cheats.SelectedIndex=idx>=0?idx:shownCheats.Length>0?0:-1;}finally{refreshing=false;}ShowCheat();}
    private void ShowCheat(){var c=Cheat();detail.Text=Game() is null?"Choose New game to create a PC record.":Game()!.Flags is null||c is not null&&c.Flags is null?"Native metadata unverified; live draft transfer is restricted.":"Imported native metadata preserved.";}
    private async Task NewGame(){string? id=null;if(await RecordEditorDialog.Show(this,"New game",null,null,null,(name,_)=>id=store.AddGame(name)))Update(id);}
    private async Task EditGame(){var g=RequireGame();if(await RecordEditorDialog.Show(this,"Edit game",g.Name,null,null,(name,_)=>store.RenameGame(g.Id,name)))Update(g.Id);}
    private async Task NewCheat(){var g=RequireGame();string? id=null;if(await RecordEditorDialog.Show(this,"New cheat",null,"",g.Name,(name,code)=>id=store.AddCheat(g.Id,name,code)))Update(g.Id,id);}
    private async Task EditCheat(){var g=RequireGame();var c=RequireCheat();if(await RecordEditorDialog.Show(this,"Edit cheat",c.Name,c.Code,g.Name,(name,code)=>store.EditCheat(g.Id,c.Id,name,code)))Update(g.Id,c.Id);}
    private async Task<bool> Confirm(string message){if(TopLevel.GetTopLevel(this) is not Window owner)return false;var w=new Window{Title="Confirm PC Database deletion",Width=480,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};Button Choice(string title,bool result){var b=new Button{Content=title};b.Click+=(_,_)=>w.Close(result);return b;}w.Content=new StackPanel{Margin=new Thickness(18),Spacing=16,Children={new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={Choice("Delete",true),Choice("Cancel",false)}}}};return await w.ShowDialog<bool>(owner);}
}
