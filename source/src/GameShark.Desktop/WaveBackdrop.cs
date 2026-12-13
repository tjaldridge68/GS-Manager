using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
namespace GameShark.Desktop;

// Original retro ocean artwork: repeating crests, troughs and a restrained foam line.
public sealed class WaveBackdrop:Control
{
    public WaveBackdrop(){IsHitTestVisible=false;ClipToBounds=true;}
    public override void Render(DrawingContext context)
    {
        base.Render(context);double w=Bounds.Width,h=Bounds.Height;if(w<=0||h<=0)return;
        var gradient=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),GradientStops=new GradientStops{new GradientStop(Color.Parse("#101B49"),0),new GradientStop(Color.Parse("#172A63"),0.44),new GradientStop(Color.Parse("#331B54"),1)}};
        context.DrawRectangle(gradient,null,new Rect(0,0,w,h));
        Point P(double x,double y)=>new(x*w,y*h);
        void Surf(string color,string edge,double y,double height,double phase,double wavelength)
        {
            StreamGeometry Crest(bool fill){var path=new StreamGeometry();using var g=path.Open();double x=phase-wavelength;g.BeginFigure(P(x,y),fill);for(;x<1+wavelength;x+=wavelength){g.CubicBezierTo(P(x+wavelength*.18,y+height*.28),P(x+wavelength*.33,y-height*.95),P(x+wavelength*.57,y-height));g.CubicBezierTo(P(x+wavelength*.78,y-height*1.05),P(x+wavelength*.63,y-height*.18),P(x+wavelength,y));}if(fill){g.LineTo(P(x,1.1));g.LineTo(P(phase-wavelength,1.1));}g.EndFigure(fill);return path;}
            var body=Crest(true);var line=Crest(false);
            context.DrawGeometry(new SolidColorBrush(Color.Parse(color)),null,body);context.DrawGeometry(null,new Pen(new SolidColorBrush(Color.Parse(edge)),1.6),line);
        }
        Surf("#804A3689","#406F60B0",.32,.13,.08,.48);Surf("#A0253C81","#506D80C0",.53,.16,-.13,.53);Surf("#A04F2675","#507E61B4",.73,.12,.14,.42);Surf("#B01C245A","#405C79B5",.94,.15,-.06,.58);
    }
}
