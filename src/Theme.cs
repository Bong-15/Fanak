using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    // Shared look for every window. It is parsed at runtime because this build has no XAML compiler.
    internal static class Theme
    {
        private const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <SolidColorBrush x:Key='Accent' Color='#1F4E79'/>
  <SolidColorBrush x:Key='AccentDark' Color='#163A5B'/>
  <SolidColorBrush x:Key='Line' Color='#D5DDE7'/>
  <SolidColorBrush x:Key='Muted' Color='#59687A'/>
  <SolidColorBrush x:Key='Surface' Color='#F3F6FA'/>
  <SolidColorBrush x:Key='Ink' Color='#1B2636'/>

  <Style TargetType='Button'>
    <Setter Property='Background' Value='White'/>
    <Setter Property='Foreground' Value='{StaticResource Ink}'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='Padding' Value='14,6'/>
    <Setter Property='MinWidth' Value='72'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border CornerRadius='8' BorderThickness='1' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='#EDF2F8'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter Property='Background' Value='#DEE7F1'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='PrimaryButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='{StaticResource Accent}'/>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='BorderBrush' Value='{StaticResource Accent}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{StaticResource AccentDark}'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter Property='Background' Value='{StaticResource AccentDark}'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter Property='BorderBrush' Value='{StaticResource Ink}'/></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='TileButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Padding' Value='12,9'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border CornerRadius='8' BorderThickness='1' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Stretch' VerticalAlignment='Top' RecognizesAccessKey='False'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter Property='Background' Value='#EDF2F8'/>
        <Setter Property='BorderBrush' Value='{StaticResource Accent}'/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{StaticResource Ink}'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='Padding' Value='6,5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Frame' CornerRadius='7' BorderThickness='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'>
            <ScrollViewer x:Name='PART_ContentHost' Focusable='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Frame' Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='PasswordBox'>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='Padding' Value='6,5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='PasswordBox'>
          <Border x:Name='Frame' CornerRadius='7' BorderThickness='1' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'>
            <ScrollViewer x:Name='PART_ContentHost' Focusable='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='ComboToggle' TargetType='ToggleButton'>
    <Border x:Name='Frame' CornerRadius='7' BorderThickness='1' Background='White' BorderBrush='{StaticResource Line}'>
      <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,9,0' Data='M0,0 L4,4 L8,0' Stroke='{StaticResource Muted}' StrokeThickness='1.4'/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='Background' Value='#F3F6FA'/></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{StaticResource Ink}'/>
    <Setter Property='Padding' Value='6,5'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Template='{StaticResource ComboToggle}' Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'/>
            <ContentPresenter x:Name='Selected' IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='9,6,24,6' VerticalAlignment='Center'/>
            <TextBox x:Name='PART_EditableTextBox' Visibility='Collapsed' BorderThickness='0' Background='Transparent' Padding='6,5'
                     Margin='1,1,24,1' VerticalContentAlignment='Center' IsReadOnly='{TemplateBinding IsReadOnly}'/>
            <Border x:Name='Focus' CornerRadius='7' BorderThickness='1' BorderBrush='Transparent' IsHitTestVisible='False'/>
            <Popup x:Name='PART_Popup' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='None'
                   IsOpen='{TemplateBinding IsDropDownOpen}'>
              <Border Background='White' BorderBrush='{StaticResource Line}' BorderThickness='1' CornerRadius='7' Margin='0,2,0,0'
                      MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}'>
                <ScrollViewer VerticalScrollBarVisibility='Auto'>
                  <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEditable' Value='True'>
              <Setter TargetName='PART_EditableTextBox' Property='Visibility' Value='Visible'/>
              <Setter TargetName='Selected' Property='Visibility' Value='Collapsed'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='Focus' Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ListBox'>
    <Setter Property='Foreground' Value='{StaticResource Ink}'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
  </Style>

  <Style TargetType='TabControl'>
    <Setter Property='BorderThickness' Value='0,1,0,0'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='Background' Value='White'/>
  </Style>

  <Style TargetType='TabItem'>
    <Setter Property='Foreground' Value='{StaticResource Muted}'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='Tab' BorderThickness='0,0,0,3' BorderBrush='Transparent' Background='Transparent' Padding='16,9'>
            <ContentPresenter ContentSource='Header' RecognizesAccessKey='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Tab' Property='BorderBrush' Value='{StaticResource Accent}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Tab' Property='Background' Value='#EDF2F8'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsSelected' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource Ink}'/>
        <Setter Property='FontWeight' Value='SemiBold'/>
      </Trigger>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='{StaticResource Ink}'/></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Card' TargetType='Border'>
    <Setter Property='Background' Value='{StaticResource Surface}'/>
    <Setter Property='CornerRadius' Value='12'/>
    <Setter Property='Padding' Value='16,14'/>
    <Setter Property='Margin' Value='0,0,0,12'/>
  </Style>

  <Style x:Key='KeyChip' TargetType='Border'>
    <Setter Property='Background' Value='White'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='BorderThickness' Value='1,1,1,3'/>
    <Setter Property='CornerRadius' Value='6'/>
    <Setter Property='Padding' Value='14,5'/>
    <Setter Property='MinWidth' Value='56'/>
  </Style>

  <Style x:Key='Heading' TargetType='TextBlock'>
    <Setter Property='FontSize' Value='14'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Foreground' Value='{StaticResource Ink}'/>
  </Style>

  <Style x:Key='Hint' TargetType='TextBlock'>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Foreground' Value='{StaticResource Muted}'/>
    <Setter Property='TextWrapping' Value='Wrap'/>
    <Setter Property='LineHeight' Value='19'/>
  </Style>
</ResourceDictionary>";

        private static ImageSource _icon;
        private static ImageSource _largeIcon;

        public static void Apply(Application app)
        {
            app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Xaml));
        }

        public static Stream OpenIconStream()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream("Fanak.ico");
        }

        // The biggest picture in the icon file, for places that draw the fox larger than a title bar does.
        public static ImageSource LargeIcon
        {
            get
            {
                if (_largeIcon == null)
                {
                    using (Stream stream = OpenIconStream())
                    {
                        _largeIcon = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderByDescending(f => f.PixelWidth).First();
                    }
                }
                return _largeIcon;
            }
        }

        public static ImageSource AppIcon
        {
            get
            {
                if (_icon == null)
                {
                    using (Stream stream = OpenIconStream())
                    {
                        _icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    }
                }
                return _icon;
            }
        }
    }
}
