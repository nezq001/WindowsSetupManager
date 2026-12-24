using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Markup;

namespace Wsm
{
    internal static class BrandDesign
    {
        internal const string Product="Winluma",ShortName="Winluma",Slogan="Make Windows yours.";
        internal const string DarkBackground="#15171C",LightBackground="#F3F5F8";
        internal const string DarkRail="#101217",LightRail="#E8EDF3";
        internal const string DarkCard="#1D2027",LightCard="#FFFFFF";
        internal const string DarkLine="#353A44",LightLine="#D5DCE6";
        internal const string DarkText="#EEF0F5",LightText="#202631";
        internal const string DarkMuted="#AAB4C2",LightMuted="#586679";
        internal const string DarkAccent="#A5B9FF",LightAccent="#314FB8";
        internal const string DarkTint="#282D47",LightTint="#E4EAFF";
        internal const int RailWidth=220,RailCompactWidth=68,Radius=8,PagePadding=28;
        internal static bool Motion { get {return SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;} }

        internal static Style ButtonStyle()
        {
            string triggers=Motion?@"<Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='hover' Storyboard.TargetProperty='Opacity' To='0.10' Duration='0:0:0.12'/></Storyboard></BeginStoryboard></Trigger.EnterActions><Trigger.ExitActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='hover' Storyboard.TargetProperty='Opacity' To='0' Duration='0:0:0.12'/></Storyboard></BeginStoryboard></Trigger.ExitActions>":"<Setter TargetName='hover' Property='Opacity' Value='0.10'/>";
            return (Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Grid><Border x:Name='frame' CornerRadius='6' BorderThickness='1' BorderBrush='{TemplateBinding BorderBrush}' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/></Border><Border x:Name='hover' CornerRadius='6' Background='{TemplateBinding Foreground}' Opacity='0' IsHitTestVisible='False'/></Grid><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'>"+triggers+@"</Trigger><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'/><Setter TargetName='frame' Property='BorderThickness' Value='2'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='frame' Property='Opacity' Value='0.70'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='frame' Property='Opacity' Value='0.43'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");
        }

        internal static Style ScrollStyle(bool light)
        {
            string rail=light?LightBackground:DarkBackground,thumb=light?"#A4B0C0":"#535C6C",active=light?"#71829A":"#8290A4";
            return (Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'><Setter Property='Width' Value='10'/><Setter Property='Background' Value='"+rail+@"'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Border Background='{TemplateBinding Background}' Padding='1'><Track x:Name='PART_Track' Orientation='{TemplateBinding Orientation}' IsDirectionReversed='True'><Track.DecreaseRepeatButton><RepeatButton x:Name='previous' Command='{x:Static ScrollBar.PageUpCommand}' Opacity='0'/></Track.DecreaseRepeatButton><Track.Thumb><Thumb MinHeight='22' Background='"+thumb+@"'><Thumb.Template><ControlTemplate TargetType='Thumb'><Border x:Name='handle' Background='{TemplateBinding Background}' CornerRadius='4'/><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='handle' Property='Background' Value='"+active+@"'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton x:Name='next' Command='{x:Static ScrollBar.PageDownCommand}' Opacity='0'/></Track.IncreaseRepeatButton></Track></Border><ControlTemplate.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/><Setter TargetName='previous' Property='Command' Value='{x:Static ScrollBar.PageLeftCommand}'/><Setter TargetName='next' Property='Command' Value='{x:Static ScrollBar.PageRightCommand}'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter><Style.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter Property='Width' Value='Auto'/><Setter Property='Height' Value='10'/></Trigger></Style.Triggers></Style>");
        }

        internal static FrameworkElement Mark(Brush ink,double size)
        {
            var grid=new Grid{Width=64,Height=64};
            grid.Children.Add(new Path{Data=Geometry.Parse("M 11,22 L 20,45 Q 22,50 24.5,45 L 32,29 L 39.5,45 Q 42,50 44,45 L 53,16"),Stroke=ink,StrokeThickness=7,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Stretch=Stretch.None});
            grid.Children.Add(new Path{Data=Geometry.Parse("M 32,6 Q 33,14 41,15 Q 33,16 32,24 Q 31,16 23,15 Q 31,14 32,6 Z"),Fill=ink,Stretch=Stretch.None});
            return new Viewbox{Width=size,Height=size,Child=grid};
        }

        internal static void Enter(UIElement element)
        {
            element.BeginAnimation(UIElement.OpacityProperty,null);
            if(!Motion)return;
            element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.78,1,TimeSpan.FromMilliseconds(200)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }

        internal static FrameworkElement Scanner(Brush accent,Brush line,Brush tint)
        {
            var grid=new Grid{Width=104,Height=104,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,14)};
            grid.Children.Add(new Ellipse{Margin=new Thickness(6),Stroke=line,StrokeThickness=2});
            grid.Children.Add(new Border{Width=62,Height=62,Background=tint,CornerRadius=new CornerRadius(24),Child=Mark(accent,30)});
            var arc=new Path{Data=Geometry.Parse("M 52,6 A 46,46 0 0 1 98,52"),Stroke=accent,StrokeThickness=3,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Width=104,Height=104,Stretch=Stretch.None};
            var rotation=new RotateTransform(0,52,52);arc.RenderTransform=rotation;grid.Children.Add(arc);
            Window owner=null;
            Action update=()=>{
                rotation.BeginAnimation(RotateTransform.AngleProperty,null);
                if(Motion&&grid.IsVisible&&owner!=null&&owner.IsActive)
                    rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(1500)){RepeatBehavior=RepeatBehavior.Forever});
            };
            EventHandler active=(s,e)=>update();
            grid.Loaded+=delegate{owner=Window.GetWindow(grid);if(owner!=null){owner.Activated+=active;owner.Deactivated+=active;}update();};
            grid.IsVisibleChanged+=delegate{update();};
            grid.Unloaded+=delegate{if(owner!=null){owner.Activated-=active;owner.Deactivated-=active;owner=null;}rotation.BeginAnimation(RotateTransform.AngleProperty,null);};
            return grid;
        }
    }
}
