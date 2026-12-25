namespace Saraff.DjVu.Archiver.Integration;

/// <summary>
/// Localized shell labels.
/// </summary>
internal static class ShellLabels {

    public static string CreateVerb(ShellIntegrationOptions options) => options.IsRussianCulture()
        ? "Создать DjVu-архив в DjVuFolio..."
        : "Create DjVu archive in DjVuFolio...";

    public static string QuickCreateVerb(ShellIntegrationOptions options) => options.IsRussianCulture()
        ? "Быстро создать DjVu-архив в DjVuFolio"
        : "Quick-create DjVu archive in DjVuFolio";

    public static string OpenVerb(ShellIntegrationOptions options) => options.IsRussianCulture()
        ? "Открыть в DjVuFolio"
        : "Open in DjVuFolio";

    public static string MountVerb(ShellIntegrationOptions options) => options.IsRussianCulture()
        ? "Подключить как диск"
        : "Mount as disk";

    public static string ProgIdDescription(ShellIntegrationOptions options) => options.IsRussianCulture()
        ? "Документ DjVu (SARAFF DjVu Folio)"
        : "DjVu document (SARAFF DjVu Folio)";

    public static string ApplicationDescription(ShellIntegrationOptions options) =>
        options.IsRussianCulture()
            ? "Редактор и сканер DjVu-архивов"
            : "DjVu archive editor and scanner";
}
