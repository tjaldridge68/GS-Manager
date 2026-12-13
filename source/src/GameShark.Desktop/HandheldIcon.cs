using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
namespace GameShark.Desktop;

// Original vector artwork; no platform-dependent emoji or font glyphs.
public sealed class HandheldIcon : Control
{
    public HandheldIcon(){Width=19;Height=26;VerticalAlignment=VerticalAlignment.Center;}
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        IBrush Ink(string color)=>new SolidColorBrush(Color.Parse(color));
        void Rect(string color,double x,double y,double w,double h)=>context.DrawRectangle(Ink(color),null,new Rect(x,y,w,h));
        var body=Geometry.Parse("M 2,1 L 17,1 18,2 18,20 Q 18,25 13,25 L 2,25 1,24 1,2 Z");
        context.DrawGeometry(Ink("#C1B5DE"),new Pen(Ink("#8271A7"),1),body);
        Rect("#35394F",3,3,13,10);Rect("#B0CA91",5,5,9,6);
        Rect("#353449",5,15,2,7);Rect("#353449",2.5,17.5,7,2);
        context.DrawGeometry(Ink("#873E84"),null,Geometry.Parse("M 14,15 L 16.5,15 16.5,17.5 14,17.5 Z M 11,19 L 13.5,19 13.5,21.5 11,21.5 Z"));
        Rect("#766C90",7,23,2,0.8);Rect("#766C90",10,23,2,0.8);
    }
}
