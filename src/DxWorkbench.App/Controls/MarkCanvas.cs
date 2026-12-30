using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Controls;

/// <summary>
/// 看图 + 标记画布。方框/圆圈/箭头/画笔都在这里画，坐标存成 0~1 比例，
/// 提交给后端时由 Python 按原图分辨率重新合成，界面缩放不影响结果。
/// 编辑模式下已画好的标记可以点选、拖动挪位置、拉控制点改大小、点右上角的叉号删除。
/// </summary>
public class MarkCanvas : Control
{
    private const double HandleSize = 9;    // 控制点方块边长
    private const double HandlePad = 7;     // 控制点命中容差
    private const double BadgeRadius = 9;   // 删除叉号半径
    private const double MinNorm = 0.02;    // 缩放时允许的最小边长（比例）

    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<MarkCanvas, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<ObservableCollection<MarkShape>?> MarksProperty =
        AvaloniaProperty.Register<MarkCanvas, ObservableCollection<MarkShape>?>(nameof(Marks));

    public static readonly StyledProperty<bool> EditModeProperty =
        AvaloniaProperty.Register<MarkCanvas, bool>(nameof(EditMode));

    public static readonly StyledProperty<IBrush> AccentBrushProperty =
        AvaloniaProperty.Register<MarkCanvas, IBrush>(nameof(AccentBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush> BadgeBrushProperty =
        AvaloniaProperty.Register<MarkCanvas, IBrush>(nameof(BadgeBrush), Brushes.Gray);

    static MarkCanvas()
    {
        AffectsRender<MarkCanvas>(AccentBrushProperty, BadgeBrushProperty);
    }

    private enum DragKind { None, Draw, Move, Resize }

    private MarkShape? _draft;
    private MarkShape? _active;        // 这次按下的操作对象（拖动/缩放）
    private MarkShape? _selected;
    private DragKind _drag;
    private int _handle = -1;
    private Point _anchor;             // 按下时的归一化坐标
    private List<Point> _snapshot = new();  // 按下时被操作对象的原始点

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public ObservableCollection<MarkShape>? Marks
    {
        get => GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    /// <summary>编辑模式下才允许画新标记、选中已有标记。</summary>
    public bool EditMode
    {
        get => GetValue(EditModeProperty);
        set => SetValue(EditModeProperty, value);
    }

    /// <summary>选中框、控制点描边色；由主题令牌提供，不写死界面色。</summary>
    public IBrush AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    /// <summary>右上角删除角标底色；由主题令牌提供。</summary>
    public IBrush BadgeBrush
    {
        get => GetValue(BadgeBrushProperty);
        set => SetValue(BadgeBrushProperty, value);
    }

    public string Tool { get; set; } = "rect";
    public Color MarkColor { get; set; } = Color.Parse("#FF2D55");

    /// <summary>当前选中的标记（编辑区关掉时清空）。</summary>
    public MarkShape? Selected
    {
        get => _selected;
        private set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
    }

    public event Action? MarksChanged;
    public event Action? SelectionChanged;

    public MarkCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            InvalidateVisual();
        }
        else if (change.Property == MarksProperty)
        {
            if (change.OldValue is ObservableCollection<MarkShape> oldCol)
                oldCol.CollectionChanged -= OnMarksCollectionChanged;
            if (change.NewValue is ObservableCollection<MarkShape> newCol)
                newCol.CollectionChanged += OnMarksCollectionChanged;
            Selected = null;
            InvalidateVisual();
        }
        else if (change.Property == EditModeProperty)
        {
            if (!EditMode) Selected = null;
            InvalidateVisual();
        }
    }

    private void OnMarksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 撤销/清空/换图后，选中的对象可能已经不在了
        if (Selected is not null && Marks?.Contains(Selected) != true) Selected = null;
        if (_active is not null && Marks?.Contains(_active) != true) _active = null;
        InvalidateVisual();
    }

    // ---------------------------------------------------------------- 坐标换算

    private Rect ImageRect()
    {
        var bmp = Source;
        if (bmp is null || Bounds.Width <= 1 || Bounds.Height <= 1) return default;
        var iw = bmp.PixelSize.Width;
        var ih = bmp.PixelSize.Height;
        if (iw <= 0 || ih <= 0) return default;
        var scale = Math.Min(Bounds.Width / iw, Bounds.Height / ih);
        var w = iw * scale;
        var h = ih * scale;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    private static Point Map(Point norm, Rect area)
        => new(area.X + norm.X * area.Width, area.Y + norm.Y * area.Height);

    private static Point Normalize(Point p, Rect area)
    {
        var x = Math.Clamp((p.X - area.X) / Math.Max(1, area.Width), 0, 1);
        var y = Math.Clamp((p.Y - area.Y) / Math.Max(1, area.Height), 0, 1);
        return new Point(x, y);
    }

    private static Rect NormBounds(IReadOnlyList<Point> pts)
    {
        if (pts.Count == 0) return default;
        double l = 1, t = 1, r = 0, b = 0;
        foreach (var p in pts)
        {
            if (p.X < l) l = p.X;
            if (p.X > r) r = p.X;
            if (p.Y < t) t = p.Y;
            if (p.Y > b) b = p.Y;
        }
        return new Rect(l, t, r - l, b - t);
    }

    private static Rect BoundsOf(MarkShape mark, Rect area)
    {
        var nb = NormBounds(mark.Points);
        return new Rect(Map(new Point(nb.Left, nb.Top), area),
            Map(new Point(nb.Right, nb.Bottom), area));
    }

    // ---------------------------------------------------------------- 绘制

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        var area = ImageRect();
        if (Source is null || area.Width <= 0) return;
        ctx.DrawImage(Source, new Rect(0, 0, Source.PixelSize.Width, Source.PixelSize.Height), area);

        var marks = Marks;
        if (marks is not null)
            foreach (var m in marks)
                DrawMark(ctx, m, area);
        if (_draft is not null) DrawMark(ctx, _draft, area);
        if (Selected is not null) DrawSelection(ctx, Selected, area);
    }

    private static void DrawMark(DrawingContext ctx, MarkShape mark, Rect area)
    {
        if (mark.Points.Count < 2) return;
        var pen = new Pen(new SolidColorBrush(mark.Color), 2.5,
            new DashStyle(null, 0), PenLineCap.Round, PenLineJoin.Round);

        if (mark.Kind == "rect")
        {
            var a = Map(mark.Points[0], area);
            var b = Map(mark.Points[^1], area);
            ctx.DrawRectangle(null, pen, new Rect(a, b));
        }
        else if (mark.Kind == "circle")
        {
            var a = Map(mark.Points[0], area);
            var b = Map(mark.Points[^1], area);
            var box = new Rect(a, b);
            ctx.DrawEllipse(null, pen, box.Center, box.Width / 2, box.Height / 2);
        }
        else if (mark.Kind == "arrow")
        {
            var a = Map(mark.Points[0], area);
            var b = Map(mark.Points[^1], area);
            ctx.DrawLine(pen, a, b);
            DrawArrowHead(ctx, a, b, mark.Color);
        }
        else
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(Map(mark.Points[0], area), false);
                for (var i = 1; i < mark.Points.Count; i++) g.LineTo(Map(mark.Points[i], area));
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, geo);
        }
    }

    private static void DrawArrowHead(DrawingContext ctx, Point from, Point to, Color color)
    {
        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        const double size = 13;
        var a1 = angle + Math.PI * 158 / 180;
        var a2 = angle - Math.PI * 158 / 180;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(to, true);
            g.LineTo(new Point(to.X + size * Math.Cos(a1), to.Y + size * Math.Sin(a1)));
            g.LineTo(new Point(to.X + size * Math.Cos(a2), to.Y + size * Math.Sin(a2)));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(new SolidColorBrush(color), null, geo);
    }

    /// <summary>选中态：虚线外框 + 控制点 + 右上角删除叉号。</summary>
    private void DrawSelection(DrawingContext ctx, MarkShape mark, Rect area)
    {
        var box = BoundsOf(mark, area);
        var accent = AccentBrush;
        var dash = new Pen(accent, 1.3, new DashStyle(new double[] { 4, 3 }, 0));
        ctx.DrawRectangle(null, dash, box.Inflate(3));

        var handlePen = new Pen(accent, 1.2);
        foreach (var (_, pos) in HandlePoints(mark, area))
        {
            var r = new Rect(pos.X - HandleSize / 2, pos.Y - HandleSize / 2, HandleSize, HandleSize);
            ctx.DrawRectangle(Brushes.White, handlePen, r);
        }

        var c = BadgeCenter(mark, area);
        ctx.DrawEllipse(BadgeBrush, null, c, BadgeRadius, BadgeRadius);
        var cross = new Pen(Brushes.White, 1.7, null, PenLineCap.Round);
        ctx.DrawLine(cross, new Point(c.X - 3.4, c.Y - 3.4), new Point(c.X + 3.4, c.Y + 3.4));
        ctx.DrawLine(cross, new Point(c.X + 3.4, c.Y - 3.4), new Point(c.X - 3.4, c.Y + 3.4));
    }

    private static List<(int Index, Point Pos)> HandlePoints(MarkShape mark, Rect area)
    {
        var list = new List<(int, Point)>();
        var pts = mark.Points;
        if (pts.Count < 2) return list;

        if (mark.Kind == "arrow")
        {
            list.Add((0, Map(pts[0], area)));
            list.Add((1, Map(pts[^1], area)));
            return list;
        }

        var nb = NormBounds(pts);
        if (mark.Kind == "brush")
        {
            // 画笔只给四个角，整体缩放
            list.Add((0, Map(new Point(nb.Left, nb.Top), area)));
            list.Add((1, Map(new Point(nb.Right, nb.Top), area)));
            list.Add((2, Map(new Point(nb.Right, nb.Bottom), area)));
            list.Add((3, Map(new Point(nb.Left, nb.Bottom), area)));
            return list;
        }

        // 方框 / 圆圈：四角 + 四边中点，共 8 个控制点
        var cx = nb.Left + nb.Width / 2;
        var cy = nb.Top + nb.Height / 2;
        var spots = new (double X, double Y)[]
        {
            (nb.Left, nb.Top), (cx, nb.Top), (nb.Right, nb.Top), (nb.Right, cy),
            (nb.Right, nb.Bottom), (cx, nb.Bottom), (nb.Left, nb.Bottom), (nb.Left, cy),
        };
        for (var i = 0; i < spots.Length; i++)
            list.Add((i, Map(new Point(spots[i].X, spots[i].Y), area)));
        return list;
    }

    private static Point BadgeCenter(MarkShape mark, Rect area)
    {
        var box = BoundsOf(mark, area);
        var x = box.Right + 12;
        var y = box.Top - 12;
        // 贴边时翻到框内侧，别画到画布外面
        if (x > area.Right - BadgeRadius - 1) x = box.Right - 12;
        if (y < area.Top + BadgeRadius + 1) y = box.Top + 12;
        x = Math.Clamp(x, area.Left + BadgeRadius, area.Right - BadgeRadius);
        y = Math.Clamp(y, area.Top + BadgeRadius, area.Bottom - BadgeRadius);
        return new Point(x, y);
    }

    // ---------------------------------------------------------------- 命中测试

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = dx * dx + dy * dy;
        if (len < 1e-6) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        var t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len;
        t = Math.Clamp(t, 0, 1);
        var px = a.X + t * dx;
        var py = a.Y + t * dy;
        return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
    }

    /// <summary>从最上面一层往下找，先点中的先算。</summary>
    private MarkShape? HitTest(Point pos, Rect area)
    {
        var marks = Marks;
        if (marks is null) return null;
        for (var i = marks.Count - 1; i >= 0; i--)
        {
            var m = marks[i];
            if (m.Points.Count < 2) continue;
            if (m.Kind == "arrow")
            {
                if (DistanceToSegment(pos, Map(m.Points[0], area), Map(m.Points[^1], area)) <= 9)
                    return m;
            }
            else if (BoundsOf(m, area).Inflate(6).Contains(pos))
            {
                return m;
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- 交互

    /// <summary>按下。返回 true 表示这次按下被画布接管（需要捕获指针）。</summary>
    public bool BeginInteraction(Point pos, bool editMode)
    {
        if (Source is null) return false;
        var area = ImageRect();
        if (area.Width <= 0) return false;

        if (!EditMode)
        {
            // 编辑区关着：画布只读，点空白处没有反应
            return false;
        }

        // 1) 选中标记右上角的删除叉号
        if (Selected is { } sel && EditMode)
        {
            var c = BadgeCenter(sel, area);
            var rx = pos.X - c.X;
            var ry = pos.Y - c.Y;
            if (rx * rx + ry * ry <= (BadgeRadius + 3) * (BadgeRadius + 3))
            {
                Marks?.Remove(sel);
                Selected = null;
                MarksChanged?.Invoke();
                return true;
            }
        }

        // 2) 选中标记的控制点 → 缩放
        if (Selected is { } chosen)
        {
            foreach (var (index, hp) in HandlePoints(chosen, area))
            {
                if (Math.Abs(pos.X - hp.X) <= HandleSize / 2 + HandlePad - 3 &&
                    Math.Abs(pos.Y - hp.Y) <= HandleSize / 2 + HandlePad - 3)
                {
                    _drag = DragKind.Resize;
                    _active = chosen;
                    _handle = index;
                    _snapshot = chosen.Points.ToList();
                    _anchor = Normalize(pos, area);
                    InvalidateVisual();
                    return true;
                }
            }
        }

        // 3) 点到已有标记 → 选中，并准备拖动
        var hit = HitTest(pos, area);
        if (hit is not null)
        {
            Selected = hit;
            _drag = DragKind.Move;
            _active = hit;
            _handle = -1;
            _snapshot = hit.Points.ToList();
            _anchor = Normalize(pos, area);
            return true;
        }

        // 4) 空白处：开一笔新标记
        Selected = null;
        if (!area.Contains(pos)) return true;
        _drag = DragKind.Draw;
        _draft = new MarkShape { Kind = Tool, Color = MarkColor };
        _draft.Points.Add(Normalize(pos, area));
        if (Tool != "brush") _draft.Points.Add(Normalize(pos, area));
        InvalidateVisual();
        return true;
    }

    public void ExtendInteraction(Point pos)
    {
        if (_drag == DragKind.None) return;
        var area = ImageRect();
        if (area.Width <= 0) return;
        var p = Normalize(pos, area);

        if (_drag == DragKind.Draw)
        {
            if (_draft is null) return;
            if (_draft.Kind == "brush")
            {
                var last = _draft.Points[^1];
                if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 0.004) _draft.Points.Add(p);
            }
            else
            {
                if (_draft.Points.Count < 2) _draft.Points.Add(p);
                else _draft.Points[^1] = p;
            }
            InvalidateVisual();
            return;
        }

        if (_active is null) return;
        if (_drag == DragKind.Move) ApplyMove(_active, p);
        else if (_drag == DragKind.Resize) ApplyResize(_active, p);
        InvalidateVisual();
    }

    public void EndInteraction()
    {
        if (_drag == DragKind.Draw && _draft is not null)
        {
            var pts = _draft.Points;
            var enough = pts.Count > 1 &&
                         (pts.Count > 3 ||
                          Math.Abs(pts[^1].X - pts[0].X) + Math.Abs(pts[^1].Y - pts[0].Y) > 0.012);
            if (enough)
            {
                Marks?.Add(_draft);
                MarksChanged?.Invoke();
                Selected = _draft;   // 刚画的直接选中，方便马上调整
            }
            _draft = null;
        }

        _drag = DragKind.None;
        _active = null;
        _handle = -1;
        _snapshot.Clear();
        InvalidateVisual();
    }

    /// <summary>整体平移：按下时的点集 + 位移，再夹回画面内。</summary>
    private void ApplyMove(MarkShape mark, Point p)
    {
        var nb = NormBounds(_snapshot);
        var dx = Math.Clamp(p.X - _anchor.X, -nb.Left, 1 - nb.Right);
        var dy = Math.Clamp(p.Y - _anchor.Y, -nb.Top, 1 - nb.Bottom);
        for (var i = 0; i < _snapshot.Count && i < mark.Points.Count; i++)
            mark.Points[i] = new Point(_snapshot[i].X + dx, _snapshot[i].Y + dy);
    }

    private void ApplyResize(MarkShape mark, Point p)
    {
        if (_snapshot.Count < 2 || mark.Points.Count < 2) return;

        if (mark.Kind == "arrow")
        {
            // 箭头就是两个端点，拉哪头改哪头
            var idx = _handle == 1 ? mark.Points.Count - 1 : 0;
            mark.Points[idx] = p;
            return;
        }

        var old = NormBounds(_snapshot);
        if (mark.Kind == "brush")
        {
            double l = old.Left, t = old.Top, r = old.Right, b = old.Bottom;
            switch (_handle)
            {
                case 0: l = p.X; t = p.Y; break;
                case 1: r = p.X; t = p.Y; break;
                case 2: r = p.X; b = p.Y; break;
                case 3: l = p.X; b = p.Y; break;
            }
            l = Math.Clamp(l, 0, 1); t = Math.Clamp(t, 0, 1);
            r = Math.Clamp(r, 0, 1); b = Math.Clamp(b, 0, 1);
            if (r - l < MinNorm) { if (_handle is 0 or 3) l = Math.Max(0, r - MinNorm); else r = Math.Min(1, l + MinNorm); }
            if (b - t < MinNorm) { if (_handle is 0 or 1) t = Math.Max(0, b - MinNorm); else b = Math.Min(1, t + MinNorm); }

            var sx = old.Width > 1e-4 ? (r - l) / old.Width : 1;
            var sy = old.Height > 1e-4 ? (b - t) / old.Height : 1;
            for (var i = 0; i < _snapshot.Count && i < mark.Points.Count; i++)
                mark.Points[i] = new Point(
                    l + (_snapshot[i].X - old.Left) * sx,
                    t + (_snapshot[i].Y - old.Top) * sy);
            return;
        }

        // 方框 / 圆圈：按控制点改边
        double left = old.Left, top = old.Top, right = old.Right, bottom = old.Bottom;
        var grabLeft = _handle is 0 or 6 or 7;
        var grabRight = _handle is 2 or 3 or 4;
        var grabTop = _handle is 0 or 1 or 2;
        var grabBottom = _handle is 4 or 5 or 6;

        if (grabLeft) left = Math.Clamp(p.X, 0, right - MinNorm);
        if (grabRight) right = Math.Clamp(p.X, left + MinNorm, 1);
        if (grabTop) top = Math.Clamp(p.Y, 0, bottom - MinNorm);
        if (grabBottom) bottom = Math.Clamp(p.Y, top + MinNorm, 1);

        mark.Points[0] = new Point(left, top);
        mark.Points[1] = new Point(right, bottom);
    }

    /// <summary>删掉当前选中的标记；没有选中就什么也不做。</summary>
    public bool DeleteSelected()
    {
        if (Selected is not { } s) return false;
        Marks?.Remove(s);
        Selected = null;
        MarksChanged?.Invoke();
        return true;
    }

    public void ClearSelection() => Selected = null;

    public void ClearDraft() => _draft = null;
}
