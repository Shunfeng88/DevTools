namespace MyDevTools.Tools;

public static class ToolCatalog
{
    // 新增工具页：在 Tools\<名字>\ 下实现 IToolPage，并在此处追加一行
    public static IReadOnlyList<IToolPage> Pages { get; } =
    [
        new JsonToolPage(),
        new CronToolPage(),
        new TimestampToolPage(),
        new UrlToolPage(),
    ];
}
