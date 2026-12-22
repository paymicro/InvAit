using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Shared.Contracts;

public class ReadFileParams
{
    [Description("Path to file. Absolute or relative. Unique in list")]
    [JsonPropertyName("path")]
    public string Path { get; set; } = null!;

    // Optionality выражена ТИПОМ (`int?` → union ["integer","null"] в strict-схеме), а НЕ
    // [DefaultValue]: так модель, которой нечего сказать про диапазон, присылает null вместо
    // выдуманного сентинела, и обязательность КЛЮЧА при этом сохраняется — strict-режим требует
    // присутствия поля, но не осмысленного значения в нём.
    //
    // Почему [DefaultValue] нельзя — с обеих сторон от nullable-типа:
    //  - при `int` он делал свойство optional для SchemaProcessor, тот заворачивал тип в
    //    ["integer","null"], и модель получала право прислать `"startLine": null`. STJ на
    //    non-nullable int бросает, JsonUtils.GetObject глотал исключение и отдавал null, а хост
    //    падал NullReferenceException'ом на `.Count`. То есть багом было не «optional», а
    //    nullable-ОБЕЩАНИЕ схемы при non-nullable ТИПЕ;
    //  - при `int?` он не добавляет к схеме ничего (nullable-тип уже делает поле optional) и лишь
    //    дописывает модели «(default '-1')» — второй источник правды рядом с текстом, ровно та
    //    ошибка, которую вычистили из DiffEdit.
    //
    // Семантика: null, -1, 0 и 1 — ОДНО И ТО ЖЕ: «от начала файла / без ограничения». Поэтому 2000
    // строк — это лимит УМОЛЧАНИЯ, а явно
    // присланное число исполняется как есть (описание поля говорит об этом прямо: обещание
    // «Maximum: 2000» код не выполнял, и модель верила описанию). `startLine: 1` — тот же срез,
    // что и «без диапазона» (skipCount 0), поэтому он сворачивается в -1 ДО ключа дедупа: иначе
    // `{startLine: null, lineCount: 2}` и `{startLine: 1, lineCount: 2}` давали две записи с
    // одинаковым заголовком. `lineCount: 1` — это счётчик, а не координата, он остаётся.
    // Нормализация null/0/1/-1 → ОДНО число и дедуп живут в ToolCore/ReadFilesPayload.TryParse,
    // в ОДНОМ месте на оба хоста (VS Code повторяет его в fileOps.ts): контракт не диктует хостам
    // форму значения, а второй источник истины здесь уже был багом.
    // Верхняя граница — одна константа на оба хоста (ReadFilesPayload.MaxLineNumber и
    // MAX_LINE_NUMBER в fileOps.ts). Она не про размер файла, а про то, что номер строки — это
    // координата в файле, а не произвольное целое: за границей начинаются галлюцинации, и такое
    // чтение всё равно нечего обслуживать.
    [Description("Start line, 1-based. lineCount counts FROM this line. null (or -1) = read from the top of the file")]
    [JsonPropertyName("startLine")]
    public int? StartLine { get; set; } = -1;

    // Про 300 KB сказано потому, что обещать «5000 строк вернут 5000» и молчать про обрезку
    // результата — хуже, чем сказать оба числа: ToolResult режет ответ с НАЧАЛА (MessageContent),
    // и модель получала хвост, не понимая, куда делись первые строки.
    [Description("How many lines to return starting at startLine. null (or -1) = to the end of the file, capped at 2000 lines (the total is then reported). An explicit count is honoured as sent, up to the 300 KB tool-result limit, which drops the beginning of very long output")]
    [JsonPropertyName("lineCount")]
    public int? LineCount { get; set; } = -1;
}
