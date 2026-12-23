using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S4d: puts the theme colours and control styles into one element's own resources. Never touches
    /// Application resources, which belong to the host.
    /// </summary>
    internal static class GbtThemeResources
    {
        private const string PrimaryButtonKey = "GbtPrimaryButton";

        internal static void Apply(ResourceDictionary target, GbtColorTheme theme)
        {
            GbtThemePalette p = GbtThemeModel.GetPalette(theme);
            Set(target, "PanelBg", p.PanelBackground);
            Set(target, "SurfaceBg", p.SurfaceBackground);
            Set(target, "CardBg", p.CardBackground);
            Set(target, "HoverBg", p.HoverBackground);
            Set(target, "SelectedBg", p.SelectedBackground);
            Set(target, "PrimaryFg", p.PrimaryText);
            Set(target, "SecondaryFg", p.SecondaryText);
            Set(target, "MutedFg", p.MutedText);
            Set(target, "AccentBrush", p.Accent);
            Set(target, "AccentHoverBrush", p.AccentHover);
            Set(target, "AccentFg", p.AccentText);
            Set(target, "BorderBrush", p.Border);
            Set(target, "DisabledFg", p.DisabledText);
            Set(target, "SuccessFg", p.SuccessText);
            Set(target, "WarningFg", p.WarningText);
            Set(target, "ErrorFg", p.ErrorText);
            if (!target.Contains(PrimaryButtonKey))
                target.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
        }

        private static void Set(ResourceDictionary target, string key, GbtRgb color)
        {
            var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
            brush.Freeze();
            target[key] = brush;
        }

        // Templates replace the system chrome, which would otherwise keep light backgrounds in the dark theme.
        private const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='Button'>
    <Setter Property='Background' Value='{DynamicResource CardBg}'/>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='Padding' Value='8,4'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource BorderBrush}'
                  BorderThickness='1' CornerRadius='3' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource HoverBg}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Chrome' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource SelectedBg}'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='{DynamicResource DisabledFg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='GbtPrimaryButton' TargetType='Button'>
    <Setter Property='Background' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='Foreground' Value='{DynamicResource AccentFg}'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource BorderBrush}'
                  BorderThickness='1' CornerRadius='3' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource AccentHoverBrush}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Chrome' Property='BorderBrush' Value='{DynamicResource PrimaryFg}'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource SurfaceBg}'/>
              <Setter Property='Foreground' Value='{DynamicResource DisabledFg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='{DynamicResource SurfaceBg}'/>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='Padding' Value='4,3'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource BorderBrush}'
                  BorderThickness='1' CornerRadius='3'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Chrome' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='Chrome' Background='Transparent' Padding='7,4'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource SelectedBg}'/>
            </Trigger>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource HoverBg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='MinHeight' Value='24'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border x:Name='Chrome' Background='{DynamicResource SurfaceBg}' BorderBrush='{DynamicResource BorderBrush}'
                          BorderThickness='1' CornerRadius='3'>
                    <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,7,0' Data='M0,0 L4,4 L8,0'
                          Stroke='{DynamicResource SecondaryFg}' StrokeThickness='1.5'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource HoverBg}'/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Margin='7,3,22,3' VerticalAlignment='Center'
                              Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
            <Popup x:Name='PART_Popup' Placement='Bottom' AllowsTransparency='True' Focusable='False'
                   IsOpen='{TemplateBinding IsDropDownOpen}'>
              <Border Background='{DynamicResource SurfaceBg}' BorderBrush='{DynamicResource BorderBrush}' BorderThickness='1'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
                      MaxHeight='{TemplateBinding MaxDropDownHeight}'>
                <ScrollViewer>
                  <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
              <Setter Property='Foreground' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ListBox'>
    <Setter Property='Background' Value='{DynamicResource SurfaceBg}'/>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='ScrollViewer.HorizontalScrollBarVisibility' Value='Auto'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListBox'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{DynamicResource BorderBrush}' BorderThickness='1'>
            <ScrollViewer Focusable='False' CanContentScroll='True'>
              <ItemsPresenter/>
            </ScrollViewer>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ListBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListBoxItem'>
          <Border x:Name='Chrome' Background='Transparent' Padding='8,4'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource HoverBg}'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource SelectedBg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TabControl'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabControl'>
          <TabPanel IsItemsHost='True'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TabItem'>
    <Setter Property='Foreground' Value='{DynamicResource SecondaryFg}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='Chrome' Background='Transparent' BorderBrush='Transparent' BorderThickness='0,0,0,2' Padding='8,4'>
            <ContentPresenter ContentSource='Header'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Chrome' Property='Background' Value='{DynamicResource HoverBg}'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Chrome' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
              <Setter Property='Foreground' Value='{DynamicResource PrimaryFg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
