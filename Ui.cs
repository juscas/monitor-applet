using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace MonitorApplet;

/// <summary>Control templates that make the text box and right-click menu look like the bar.</summary>
static class Ui
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    /// <summary>A flat text box: just a border and the text, no blue focus glow.</summary>
    public static readonly ControlTemplate BoxTemplate = (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate TargetType='TextBox' {Ns}>" +
        "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='2' Padding='3,0'>" +
        "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>" +
        "</Border></ControlTemplate>");

    /// <summary>Styles for a dark, monospace context menu in the bar's theme.</summary>
    public static ResourceDictionary MenuStyles(ThemeConfig t, StyleConfig s)
    {
        string A(string v) => SecurityElement.Escape(v);
        var weight = s.Bold ? "Bold" : "Normal";
        var xaml = $@"<ResourceDictionary {Ns}>
  <Style x:Key='menu' TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='FontFamily' Value='{A(s.Font)}'/>
    <Setter Property='FontSize' Value='{s.FontSize.ToString(System.Globalization.CultureInfo.InvariantCulture)}'/>
    <Setter Property='FontWeight' Value='{weight}'/>
    <Setter Property='Foreground' Value='{t.Foreground}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ContextMenu'>
        <Border Background='{t.Background}' BorderBrush='{t.Border}' BorderThickness='1' Padding='3'>
          <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
        </Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='MenuItem'>
        <Border x:Name='b' Background='Transparent' Padding='8,3,18,3' CornerRadius='2'>
          <ContentPresenter ContentSource='Header' RecognizesAccessKey='False'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='{t.Hover}'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='{t.Dim}'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='sep' TargetType='Separator'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Separator'><Border Height='1' Margin='4,3' Background='{t.Border}'/></ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
        return (ResourceDictionary)XamlReader.Parse(xaml);
    }
}
