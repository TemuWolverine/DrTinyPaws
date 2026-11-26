using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace DrTinyPaws.Controls;

public class FloatingActionMenuItem : Button
{
    public static readonly StyledProperty<object?> BadgeProperty = AvaloniaProperty.Register<FloatingActionMenuItem, object?>(nameof(Badge));
    public static readonly StyledProperty<IDataTemplate?> BadgeTemplateProperty = AvaloniaProperty.Register<FloatingActionMenuItem, IDataTemplate?>(nameof(BadgeTemplate));
    public static readonly StyledProperty<object?> IconProperty = AvaloniaProperty.Register<FloatingActionMenuItem, object?>(nameof(Icon));
    public static readonly StyledProperty<IDataTemplate?> IconTemplateProperty = AvaloniaProperty.Register<FloatingActionMenuItem, IDataTemplate?>(nameof(IconTemplate));

    public object? Badge
    {
        get => GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }

    public IDataTemplate? BadgeTemplate
    {
        get => GetValue(BadgeTemplateProperty);
        set => SetValue(BadgeTemplateProperty, value);
    }

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public IDataTemplate? IconTemplate
    {
        get => GetValue(IconTemplateProperty);
        set => SetValue(IconTemplateProperty, value);
    }

    protected override void OnClick()
    {
        base.OnClick();

        var parentMenu = this.FindAncestorOfType<FloatingActionMenu>();
        if (parentMenu != null && parentMenu.AutoCloseOnClick)
        {
            parentMenu.IsOpen = false;
        }
    }
}