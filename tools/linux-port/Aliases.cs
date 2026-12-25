namespace LinuxPort;

/// <summary>WPF types that are an Avalonia type under the same or another name. Everything else the pages use is a
/// class of its own in CloudLauncher.Linux/Wpf, under WPF's namespaces.</summary>
internal static class Aliases
{
    public static readonly Dictionary<string, string> Map = Build();

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>();
        void Same(string ns, string names) { foreach (var n in names.Split(' ')) map[n] = ns + "." + n; }
        Same("Avalonia.Controls", "Button ComboBox ComboBoxItem ListBox ListBoxItem "
            + "MenuItem Separator ScrollViewer TextBox RadioButton Slider ProgressBar TabControl TabItem ItemsControl ContentControl Decorator Expander "
            + "Label ColumnDefinition RowDefinition GridLength GridUnitType Dock SelectionChangedEventArgs TextChangedEventArgs ScrollChangedEventArgs "
            + "SizeChangedEventArgs WindowState WindowStartupLocation VirtualizingStackPanel ItemCollection");
        Same("System.Windows.Controls", "Grid StackPanel DockPanel WrapPanel Canvas Image");
        map["Panel"] = "Avalonia.Controls.Panel";
        map["UniformGrid"] = "System.Windows.Controls.Primitives.UniformGrid";
        Same("Avalonia.Controls.Primitives", "ToggleButton ScrollBarVisibility");
        Same("Avalonia.Controls.Shapes", "Ellipse Rectangle Path Shape");
        Same("Avalonia.Media", "Color Colors SolidColorBrush FontFamily FontWeight FlowDirection TextAlignment TextTrimming TextWrapping Stretch "
            + "TranslateTransform ScaleTransform RotateTransform TransformGroup Transform LinearGradientBrush ImageBrush GradientStop TileMode Typeface FillRule AlignmentX AlignmentY "
            + "RectangleGeometry EllipseGeometry LineGeometry PathGeometry PathFigure BezierSegment QuadraticBezierSegment CombinedGeometry GeometryCombineMode PenLineJoin PenLineCap "
            + "TextDecorations DashStyle");
        Same("Avalonia.Input", "Key Cursor KeyBinding MouseButton");
        Same("Avalonia.Interactivity", "RoutedEventArgs");
        Same("Avalonia.Layout", "HorizontalAlignment VerticalAlignment Orientation");
        Same("Avalonia", "Point Rect Size Vector Thickness CornerRadius");
        map["ScrollBarVisibility"] = "Avalonia.Controls.Primitives.ScrollBarVisibility";
        map["CheckBox"] = "Avalonia.Controls.CheckBox";
        map["TextBlock"] = "System.Windows.Controls.TextBlock";
        map["TextElement"] = "Avalonia.Controls.Documents.TextElement";
        map["Run"] = "Avalonia.Controls.Documents.Run";
        map["DependencyObject"] = "Avalonia.AvaloniaObject";
        map["DependencyProperty"] = "Avalonia.AvaloniaProperty";
        map["UIElement"] = "Avalonia.Controls.Control";
        map["FrameworkElement"] = "Avalonia.Controls.Control";
        map["Control"] = "Avalonia.Controls.Primitives.TemplatedControl";
        map["ButtonBase"] = "Avalonia.Controls.Button";
        map["TextBoxBase"] = "Avalonia.Controls.TextBox";
        map["Visual"] = "Avalonia.Visual";
        map["RoutedEventHandler"] = "System.EventHandler<Avalonia.Interactivity.RoutedEventArgs>";
        map["TextChangedEventHandler"] = "System.EventHandler<Avalonia.Controls.TextChangedEventArgs>";
        map["ScrollChangedEventHandler"] = "System.EventHandler<Avalonia.Controls.ScrollChangedEventArgs>";
        map["SelectionChangedEventHandler"] = "System.EventHandler<Avalonia.Controls.SelectionChangedEventArgs>";
        map["SizeChangedEventHandler"] = "System.EventHandler<Avalonia.Controls.SizeChangedEventArgs>";
        map["SizeChangedInfo"] = "Avalonia.Controls.SizeChangedEventArgs";
        map["PlacementMode"] = "Avalonia.Controls.PlacementMode";
        map["DropShadowEffect"] = "Avalonia.Media.DropShadowDirectionEffect";
        map["FontStyle"] = "Avalonia.Media.FontStyle";
        map["FontStretch"] = "Avalonia.Media.FontStretch";
        map["GeometryGroup"] = "Avalonia.Media.GeometryGroup";
        map["MatrixTransform"] = "Avalonia.Media.MatrixTransform";
        map["Matrix"] = "Avalonia.Matrix";
        map["Style"] = "Avalonia.Styling.ControlTheme";
        map["Setter"] = "Avalonia.Styling.Setter";
        map["Brush"] = "Avalonia.Media.IBrush";
        map["Brushes"] = "CloudLauncher.Wpf.WpfBrushes";
        map["ImageSource"] = "Avalonia.Media.IImage";
        map["Geometry"] = "Avalonia.Media.Geometry";
        map["DrawingContext"] = "Avalonia.Media.DrawingContext";
        map["Pen"] = "Avalonia.Media.Pen";
        map["KeyEventArgs"] = "Avalonia.Input.KeyEventArgs";
        map["ModifierKeys"] = "Avalonia.Input.KeyModifiers";
        map["IInputElement"] = "Avalonia.Input.IInputElement";
        map["IValueConverter"] = "Avalonia.Data.Converters.IValueConverter";
        map["DataTemplate"] = "Avalonia.Markup.Xaml.Templates.DataTemplate";
        map["ItemsPanelTemplate"] = "Avalonia.Markup.Xaml.Templates.ItemsPanelTemplate";
        map["Binding"] = "Avalonia.Data.Binding";
        map["FrameworkContentElement"] = "Avalonia.StyledElement";
        map["DynamicResourceExtension"] = "Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension";
        map["BitmapCreateOptions"] = "CloudLauncher.Platform.BitmapCreateOptions";
        map["GeometryDrawing"] = "Avalonia.Media.GeometryDrawing";
        map["DrawingBrush"] = "Avalonia.Media.DrawingBrush";
        map["LineSegment"] = "Avalonia.Media.LineSegment";
        map["BrushMappingMode"] = "Avalonia.Media.BrushMappingMode";
        map["ResourceDictionary"] = "Avalonia.Controls.ResourceDictionary";
        return map;
    }
}
