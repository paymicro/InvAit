namespace UIBlazor.Services;

/// <summary>
/// Правила нормализации и сравнения пути воркспейса — ОДНО место на двух потребителей:
/// штамповку в <see cref="ChatService"/> и подсветку в <c>RecentSessionsPicker</c>.
/// Две копии нормализации расходятся молча, поэтому вторая не заводится.
/// <para>
/// Две РАЗНЫЕ обязанности, и их нельзя слить в одну:
/// <see cref="Normalize"/> даёт значение для хранения и показа (путь выглядит так, как его
/// прислал хост: <c>C:\Repo</c> в VS, <c>/home/user/repo</c> в VS Code), а
/// <see cref="ComparisonKey"/> — ключ, по которому пути СРАВНИВАЮТСЯ, и там разделители уже
/// сведены к одному виду. Иначе либо сравнение ломается на <c>C:\Repo</c> против
/// <c>C:/Repo</c>, либо пользователь видит «чужой» вид пути.
/// </para>
/// </summary>
public static class WorkspacePath
{
    /// <summary>
    /// Значение для хранения и показа: обрезает пробелы и ХВОСТОВЫЕ разделители
    /// (<c>\</c> и <c>/</c>), чтобы «C:\Repo\» и «C:\Repo» были одним значением.
    /// Разделители ВНУТРИ пути не переписываются — путь показывается пользователю как есть.
    /// Пустое/пробельное значение даёт <see cref="string.Empty"/> («воркспейс неизвестен»).
    /// <para>
    /// Корень тома сохраняет разделитель: <c>C:\</c> и <c>/</c> — это папки, а <c>C:</c> и
    /// пустая строка — нет; срезать у них разделитель значило бы показать в списке не путь.
    /// </para>
    /// </summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim();
        var trimmedEnd = trimmed.TrimEnd('\\', '/');

        // Разделитель не срезали — возвращаем как есть (в т.ч. "C:" — это уже корень).
        if (trimmedEnd.Length == trimmed.Length)
            return trimmed;

        // "C:\" → "C:" + "\"; "\" или "/" → сам символ. Всё остальное — без хвостового разделителя.
        if (trimmedEnd.Length == 0)
            return trimmed[..1];
        if (trimmedEnd.Length == 2 && trimmedEnd[1] == ':')
            return trimmedEnd + trimmed[^1];

        return trimmedEnd;
    }

    /// <summary>
    /// Ключ сравнения: <see cref="Normalize"/>, затем разделители сведены к <c>/</c> и регистр
    /// понижен. Нужен потому, что один и тот же каталог приходит с разными разделителями —
    /// <c>C:\Repo</c> из VS и <c>C:/Repo</c> из VS Code (или из <c>Path.Combine</c> на другой
    /// платформе), — а сравнивать надо папки, а не написания.
    /// <para>
    /// Регистр понижается намеренно: пути Windows регистронезависимы, а ложное срабатывание
    /// подсветки безвредно — в отличие от пропущенной подсветки из-за <c>C:\Repo</c> против
    /// <c>c:\repo</c>. Побочный эффект: на Unix <c>/tmp/a\b</c> и <c>/tmp/a/b</c> считаются
    /// одной папкой — цена за сшивание двух платформ, и она безвредна.
    /// </para>
    /// </summary>
    public static string ComparisonKey(string? path)
    {
        var normalized = Normalize(path);

        return normalized.Length == 0
            ? string.Empty
            : normalized.Replace('\\', '/').ToLowerInvariant();
    }

    /// <summary>
    /// Один ли это воркспейс. Путь пустой хотя бы с одной стороны — сравнение НЕ
    /// утверждает совпадения: «неизвестно» не равно «неизвестно», иначе подсветились бы
    /// все старые сессии сразу, как только контекст ещё не пришёл.
    /// </summary>
    public static bool AreSame(string? left, string? right)
    {
        var a = ComparisonKey(left);
        var b = ComparisonKey(right);

        return a.Length > 0 && string.Equals(a, b, StringComparison.Ordinal);
    }
}
