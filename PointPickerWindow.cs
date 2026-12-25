using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GClient.Interop;
using GClient.Services;

namespace GClient;

/// <summary>
/// Borderless full-desktop overlay used to pick ordered click targets. Left-click
/// drops a numbered marker, right-click or Esc closes and Backspace removes the
/// last point. Coordinates are physical screen pixels, ready for SendInput.
/// </summary>
public sealed class PointPickerWindow : Window
{
    private const int MaxPoints = 200;

    private readonly List<ClickPoint> _points = new();
    private readonly Canvas _canvas = new();
    private readonly TextBlock _hint = new();
    private readonly double _scaleX = 1.0, _scaleY = 1.0;
    private readonly int _originX, _originY;

    public IReadOnlyList<ClickPoint> Points => _points;

    public PointPickerWindow(IEnumerable<ClickPoint>? existing = null)
    {
        Native.GetVirtualScreenBounds(out _originX, out _originY, out int virtualW, out int virtualH);

        try
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            if (g.DpiX > 0) _scaleX = g.DpiX / 96.0;
            if (g.DpiY > 0) _scaleY = g.DpiY / 96.0;
        }
        catch { _scaleX = _scaleY = 1.0; }

        if (existing is not null)
            foreach (var p in existing.Take(MaxPoints))
                if (p is not null) _points.Add(new ClickPoint(p.X, p.Y));

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = true;
        Focusable = true;
        Cursor = Cursors.Cross;
        Title = "Pick click targets";

        Left = _originX / _scaleX;
        Top = _originY / _scaleY;
        Width = Math.Max(1, virtualW / _scaleX);
        Height = Math.Max(1, virtualH / _scaleY);

        var root = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(48, 8, 14, 26)),
            Focusable = true
        };
        root.Children.Add(_canvas);
        _canvas.IsHitTestVisible = false;

        _hint.Foreground = Brushes.White;
        _hint.FontSize = 13;
        _hint.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        _hint.FontWeight = FontWeights.SemiBold;

        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 16, 24, 40)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(96, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(20, 11, 20, 11),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 24, 0, 0),
            IsHitTestVisible = false,
            Child = _hint
        };
        root.Children.Add(pill);
        Content = root;

        PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            AddPointAtCursor();
        };
        PreviewMouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Back && _points.Count > 0)
            {
                e.Handled = true;
                _points.RemoveAt(_points.Count - 1);
                RebuildMarkers();
            }
        };
        Loaded += (_, _) =>
        {
            RebuildMarkers();
            Topmost = true;
            Activate();
            root.Focus();
        };
    }

    private void AddPointAtCursor()
    {
        if (_points.Count >= MaxPoints) { UpdateHint(); return; }
        if (!Native.GetCursorPosition(out int x, out int y)) return;

        _points.Add(new ClickPoint(x, y));
        RebuildMarkers();
    }

    private void RebuildMarkers()
    {
        _canvas.Children.Clear();

        for (int i = 0; i < _points.Count; i++)
        {
            var point = _points[i];
            string label = (i + 1).ToString();
            double w = label.Length <= 1 ? 28 : 28 + (label.Length - 1) * 8;

            var badge = new Border
            {
                Width = w,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(244, 12, 140, 255)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = Brushes.White,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            double x = (point.X - _originX) / _scaleX;
            double y = (point.Y - _originY) / _scaleY;
            Canvas.SetLeft(badge, x - w / 2);
            Canvas.SetTop(badge, y - 14);
            _canvas.Children.Add(badge);
        }

        UpdateHint();
    }

    private void UpdateHint()
    {
        string count = _points.Count == 0
            ? string.Empty
            : _points.Count == 1 ? "1 target" : $"{_points.Count} targets";

        _hint.Text = _points.Count == 0
            ? "Left-click to add numbered targets · right-click or Esc to finish"
            : $"{count} · left-click to add · Backspace removes last · right-click or Esc to finish";
    }
}
