using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Orientation = Android.Widget.Orientation;

namespace InvoiceCreator.Mobile;

/// <summary>Кирпичики экранов из макета design/concepts/4-zenmoney.html.</summary>
class Ui(Context context)
{
    readonly bool dark = (context.Resources!.Configuration!.UiMode & UiMode.NightMask) == UiMode.NightYes;

    public Color Back => Pick("#F4F5F7", "#121417");
    public Color Surface => Pick("#FFFFFF", "#1C1F24");
    public Color Ink => Pick("#1B1E23", "#F1F3F5");
    public Color Mute => Pick("#5F6672", "#A3ABB6");
    public Color Line => Pick("#E7E9ED", "#2B2F36");
    public Color Accent => Pick("#0B7A55", "#3FD49B");
    public Color OnAccent => Pick("#FFFFFF", "#062B1D");
    public Color Soft => Pick("#E3F4EC", "#17352A");
    public Color Warn => Pick("#8A5300", "#FFCB70");
    public Color WarnBack => Pick("#FFF1D6", "#3A2C10");

    Color Pick(string light, string night) => Color.ParseColor(dark ? night : light);

    public int Dp(int value) => (int)TypedValue.ApplyDimension(ComplexUnitType.Dip, value, context.Resources!.DisplayMetrics);

    public TextView Text(string text, float size = 15, Color? color = null, bool bold = false, bool center = false)
    {
        var view = new TextView(context) { Text = text };
        view.SetTextSize(ComplexUnitType.Sp, size);
        view.SetTextColor(color ?? Ink);
        if (bold) view.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        if (center) view.Gravity = GravityFlags.CenterHorizontal;
        return view;
    }

    public LinearLayout Column(params View[] children) => Stack(Orientation.Vertical, children);

    LinearLayout Stack(Orientation orientation, View[] children)
    {
        var layout = new LinearLayout(context) { Orientation = orientation };
        foreach (var child in children) layout.AddView(child);
        return layout;
    }

    static LinearLayout.LayoutParams Wide(float weight = 0) => weight == 0
        ? new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) : new(0, ViewGroup.LayoutParams.WrapContent, weight);

    GradientDrawable Fill(Color color, int radius)
    {
        var shape = new GradientDrawable();
        shape.SetColor(color);
        shape.SetCornerRadius(Dp(radius));
        return shape;
    }

    void Touch(View view, Action click)
    {
        var ripple = new TypedValue();
        context.Theme!.ResolveAttribute(Android.Resource.Attribute.SelectableItemBackground, ripple, true);
        view.Foreground = context.GetDrawable(ripple.ResourceId);
        view.Clickable = view.Focusable = true;
        view.Click += (_, _) => click();
    }

    public View Card(IEnumerable<View> rows)
    {
        var card = Column();
        card.Background = Fill(Surface, 16);
        card.ClipToOutline = true;
        foreach (var row in rows)
        {
            if (card.ChildCount > 0)
            {
                var line = new View(context);
                line.SetBackgroundColor(Line);
                card.AddView(line, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(1)));
            }
            card.AddView(row);
        }
        card.LayoutParameters = new LinearLayout.LayoutParams(Wide()) { BottomMargin = Dp(10) };
        return card;
    }

    public View Item(string mark, string title, string subtitle, string sum = "", string under = "", Action? click = null, bool warn = false, bool income = false)
    {
        var dot = Text(mark, mark.Length > 1 ? 12 : 16, warn ? Warn : Accent, true);
        dot.Gravity = GravityFlags.Center;
        dot.Background = Fill(warn ? WarnBack : Soft, 19);
        dot.ImportantForAccessibility = ImportantForAccessibility.No;

        var middle = Column(Text(title));
        if (subtitle != "")
        {
            var second = Text(subtitle, 12.5f, Mute);
            second.SetMaxLines(2);
            second.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            middle.AddView(second);
        }

        var row = Stack(Orientation.Horizontal, []);
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(14), Dp(11), Dp(14), Dp(11));
        row.AddView(dot, new LinearLayout.LayoutParams(Dp(38), Dp(38)) { RightMargin = Dp(12) });
        row.AddView(middle, Wide(1));
        if (sum != "")
        {
            var value = Text(sum, 15, income ? Accent : Ink, true);
            var right = Column(value);
            if (under != "") right.AddView(Text(under, 12.5f, Mute));
            for (var i = 0; i < right.ChildCount; i++) ((TextView)right.GetChildAt(i)!).Gravity = GravityFlags.End;
            row.AddView(right, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Dp(8) });
        }
        if (click != null) Touch(row, click);
        return row;
    }

    public View Head(string left, string right = "")
    {
        var row = Stack(Orientation.Horizontal, []);
        row.SetPadding(Dp(14), Dp(8), Dp(14), Dp(6));
        row.AddView(Text(left, 12.5f, Mute), Wide(1));
        row.AddView(Text(right, 12.5f, Mute));
        return row;
    }

    public (View View, TextView Sum) Total(string caption, string sum)
    {
        var value = Text(sum, 32, bold: true, center: true);
        var total = Column(Text(caption, 14, Mute, center: true), value);
        total.SetPadding(0, Dp(4), 0, Dp(16));
        return (total, value);
    }

    public View Button(string text, Action click)
    {
        var button = Text(text, 15, OnAccent, true);
        button.Gravity = GravityFlags.Center;
        button.Background = Fill(Accent, 14);
        button.ClipToOutline = true;
        button.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        button.LayoutParameters = new LinearLayout.LayoutParams(Wide()) { TopMargin = Dp(8), BottomMargin = Dp(8) };
        Touch(button, click);
        return button;
    }

    public View Note(string text)
    {
        var view = Text(text, 13, Warn);
        view.Background = Fill(WarnBack, 12);
        view.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
        view.LayoutParameters = new LinearLayout.LayoutParams(Wide()) { BottomMargin = Dp(10) };
        return view;
    }

    public EditText Input(string value, Android.Text.InputTypes type)
    {
        var input = new EditText(context) { Text = value, InputType = type };
        input.SetTextColor(Ink);
        input.SetTextSize(ComplexUnitType.Sp, 15);
        input.SetPadding(Dp(14), Dp(10), Dp(14), Dp(12));
        input.Background = null;
        return input;
    }

    public View Field(string title, EditText input)
    {
        var label = Text(title, 12.5f, Mute);
        label.SetPadding(Dp(14), Dp(10), Dp(14), 0);
        input.Id = View.GenerateViewId();
        label.LabelFor = input.Id;
        return Column(label, input);
    }

    public View Round(string mark, string description, Action click)
    {
        var button = Text(mark, 30, OnAccent);
        button.Gravity = GravityFlags.Center;
        button.Background = Fill(Accent, 28);
        button.ClipToOutline = true;
        button.Elevation = Dp(6);
        button.ContentDescription = description;
        Touch(button, click);
        return button;
    }

    public View Route(params (string Title, bool Done)[] steps)
    {
        var row = Stack(Orientation.Horizontal, []);
        row.SetPadding(Dp(8), 0, Dp(8), Dp(14));
        foreach (var (title, done) in steps)
        {
            var bar = new View(context);
            bar.SetBackgroundColor(done ? Accent : Line);
            var step = Column();
            step.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(3)));
            step.AddView(Text(title, 12, done ? Ink : Mute, done, true), Wide());
            step.ContentDescription = done ? $"{title} ✓" : title;
            row.AddView(step, Wide(1));
        }
        return row;
    }

    public View Nav(int selected, Action<int> choose, params (int Icon, string Title)[] tabs)
    {
        var row = Stack(Orientation.Horizontal, []);
        row.SetBackgroundColor(Surface);
        for (var i = 0; i < tabs.Length; i++)
        {
            var (index, color) = (i, i == selected ? Accent : Mute);
            var icon = new ImageView(context);
            icon.SetImageResource(tabs[i].Icon);
            icon.SetColorFilter(color);
            var tab = Column(icon, Text(tabs[i].Title, 12, color, i == selected, true));
            tab.SetPadding(0, Dp(9), 0, Dp(11));
            tab.Selected = i == selected;
            Touch(tab, () => choose(index));
            row.AddView(tab, Wide(1));
        }
        return row;
    }
}
