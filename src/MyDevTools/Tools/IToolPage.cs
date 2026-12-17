namespace MyDevTools.Tools;

public interface IToolPage
{
    string Title { get; }
    Color Accent => Theme.Accent;
    Color AccentLight => Theme.AccentLight;
    Control CreateView();
}
