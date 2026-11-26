using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Material.Icons;
using Material.Icons.Avalonia;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Controls;

[TemplatePart("PART_BackdropScrim", typeof(Border))]
[TemplatePart("PART_ItemsContainer", typeof(StackPanel))]
[TemplatePart("PART_FabBorder", typeof(Border))]
[TemplatePart("PART_FabButton", typeof(Button))]
[TemplatePart("PART_FabIcon", typeof(MaterialIcon))]
public class FloatingActionMenu : ItemsControl
{
    public static readonly StyledProperty<bool> AutoCloseOnClickProperty = AvaloniaProperty.Register<FloatingActionMenu, bool>(nameof(AutoCloseOnClick), true);
    public static readonly StyledProperty<bool> CloseOnBackdropClickProperty = AvaloniaProperty.Register<FloatingActionMenu, bool>(nameof(CloseOnBackdropClick), true);
    public static readonly StyledProperty<bool> CloseOnEscapeProperty = AvaloniaProperty.Register<FloatingActionMenu, bool>(nameof(CloseOnEscape), true);
    public static readonly StyledProperty<object?> ContentProperty = AvaloniaProperty.Register<FloatingActionMenu, object?>(nameof(Content));
    public static readonly StyledProperty<IDataTemplate?> ContentTemplateProperty = AvaloniaProperty.Register<FloatingActionMenu, IDataTemplate?>(nameof(ContentTemplate));
    public static readonly StyledProperty<object?> FooterProperty = AvaloniaProperty.Register<FloatingActionMenu, object?>(nameof(Footer));
    public static readonly StyledProperty<IDataTemplate?> FooterTemplateProperty = AvaloniaProperty.Register<FloatingActionMenu, IDataTemplate?>(nameof(FooterTemplate));
    public static readonly StyledProperty<MaterialIconKind> IconKindProperty = AvaloniaProperty.Register<FloatingActionMenu, MaterialIconKind>(nameof(IconKind), MaterialIconKind.Plus);
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<FloatingActionMenu, bool>(nameof(IsOpen), defaultBindingMode: BindingMode.TwoWay);

    private CancellationTokenSource? _animationCts;
    private Border? _fabBorder;
    private Button? _fabButton;
    private MaterialIcon? _fabIcon;
    private StackPanel? _itemsContainer;
    private Border? _scrim;

    public bool AutoCloseOnClick
    {
        get => GetValue(AutoCloseOnClickProperty);
        set => SetValue(AutoCloseOnClickProperty, value);
    }

    public bool CloseOnBackdropClick
    {
        get => GetValue(CloseOnBackdropClickProperty);
        set => SetValue(CloseOnBackdropClickProperty, value);
    }

    public bool CloseOnEscape
    {
        get => GetValue(CloseOnEscapeProperty);
        set => SetValue(CloseOnEscapeProperty, value);
    }

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public IDataTemplate? ContentTemplate
    {
        get => GetValue(ContentTemplateProperty);
        set => SetValue(ContentTemplateProperty, value);
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    public IDataTemplate? FooterTemplate
    {
        get => GetValue(FooterTemplateProperty);
        set => SetValue(FooterTemplateProperty, value);
    }

    public MaterialIconKind IconKind
    {
        get => GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    static FloatingActionMenu()
    {
        IsOpenProperty.Changed.AddClassHandler<FloatingActionMenu>((menu, e) =>
        {
            if (e.NewValue is bool isOpen)
            {
                menu.UpdateVisualState(isOpen);
            }
        });
    }

    public FloatingActionMenu()
    {
        KeyDown += OnMenuKeyDown;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        if (ItemTemplate != null)
        {
            return new ContentPresenter();
        }

        return new FloatingActionMenuItem();
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        recycleKey = null;
        return item is not Control;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_scrim != null)
        {
            _scrim.PointerPressed -= OnScrimPointerPressed;
        }

        if (_fabButton != null)
        {
            _fabButton.Click -= OnFabButtonClick;
        }

        _scrim = e.NameScope.Find<Border>("PART_BackdropScrim");
        _itemsContainer = e.NameScope.Find<StackPanel>("PART_ItemsContainer");
        _fabBorder = e.NameScope.Find<Border>("PART_FabBorder");
        _fabButton = e.NameScope.Find<Button>("PART_FabButton");
        _fabIcon = e.NameScope.Find<MaterialIcon>("PART_FabIcon");

        if (_scrim != null)
        {
            _scrim.PointerPressed += OnScrimPointerPressed;
        }

        if (_fabButton != null)
        {
            _fabButton.Click += OnFabButtonClick;
        }

        UpdateVisualState(IsOpen, immediate: true);
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is ContentPresenter presenter)
        {
            presenter.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        }
        else if (container is FloatingActionMenuItem menuItem && item is not Control)
        {
            menuItem.DataContext = item;
            if (menuItem.Content == null)
            {
                menuItem.Content = item;
            }
        }
    }

    private void OnFabButtonClick(object? sender, RoutedEventArgs e)
    {
        IsOpen = !IsOpen;
    }

    private void OnMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (CloseOnEscape && e.Key == Key.Escape && IsOpen)
        {
            IsOpen = false;
            e.Handled = true;
        }
    }

    private void OnScrimPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (CloseOnBackdropClick)
        {
            IsOpen = false;
        }
    }

    private async void UpdateVisualState(bool isOpen, bool immediate = false)
    {
        if (_scrim == null || _itemsContainer == null || _fabIcon == null)
            return;

        _animationCts?.Cancel();
        _animationCts = new CancellationTokenSource();
        var token = _animationCts.Token;

        if (isOpen)
        {
            _scrim.IsVisible = true;
            _itemsContainer.IsVisible = true;

            if (!immediate)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                if (token.IsCancellationRequested) return;
            }

            _scrim.Opacity = 1;
            _itemsContainer.Opacity = 1;
            _itemsContainer.RenderTransform = TransformOperations.Parse("scale(1, 1) translate(0px, 0px)");
            _fabIcon.RenderTransform = TransformOperations.Parse("rotate(135deg)");
            ApplyFabAppearance(isOpen: true);
        }
        else
        {
            ApplyFabAppearance(isOpen: false);

            if (immediate || !_itemsContainer.IsVisible)
            {
                _scrim.Opacity = 0;
                _itemsContainer.Opacity = 0;
                _scrim.IsVisible = false;
                _itemsContainer.IsVisible = false;
                _fabIcon.RenderTransform = TransformOperations.Parse("rotate(0deg)");
                return;
            }

            _scrim.Opacity = 0;
            _itemsContainer.Opacity = 0;
            _itemsContainer.RenderTransform = TransformOperations.Parse("scale(0.82, 0.82) translate(8px, 16px)");
            _fabIcon.RenderTransform = TransformOperations.Parse("rotate(0deg)");

            try
            {
                await Task.Delay(250, token);
                if (!token.IsCancellationRequested)
                {
                    _scrim.IsVisible = false;
                    _itemsContainer.IsVisible = false;
                }
            }
            catch (TaskCanceledException)
            {
            }
        }
    }

    private void ApplyFabAppearance(bool isOpen)
    {
        var corner = isOpen ? new CornerRadius(28) : new CornerRadius(16);
        if (_fabBorder != null) _fabBorder.CornerRadius = corner;
        if (_fabButton != null)
        {
            _fabButton.CornerRadius = corner;
            if (isOpen && this.TryFindResource("M3PrimaryBrush", ActualThemeVariant, out var primary) && primary is Avalonia.Media.IBrush primaryBrush)
            {
                _fabButton.Background = primaryBrush;
            }
            else
            {
                _fabButton.ClearValue(TemplatedControl.BackgroundProperty);
            }
        }

        if (_fabIcon != null)
        {
            if (isOpen && this.TryFindResource("M3OnPrimaryBrush", ActualThemeVariant, out var onPrimary) && onPrimary is Avalonia.Media.IBrush onPrimaryBrush)
            {
                _fabIcon.Foreground = onPrimaryBrush;
            }
            else
            {
                _fabIcon.ClearValue(TemplatedControl.ForegroundProperty);
            }
        }
    }
}