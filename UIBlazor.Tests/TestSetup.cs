namespace UIBlazor.Tests;

/// <summary>
/// Assembly-wide test defaults. Registered as an xUnit assembly fixture (see
/// <c>AssemblyInfo.cs</c>), so it runs once in the TEST HOST process before the first test.
/// <para>
/// It must NOT be a <c>[ModuleInitializer]</c>. The module initializer of the test assembly runs
/// in the MTP CONTROLLER process too — the controller loads the test assembly to call
/// <c>SelfRegisteredExtensions.AddSelfRegisteredExtensions</c>, and that happens BEFORE coverlet
/// instruments the modules. Touching <see cref="HeadlessMocker.DebugToolDelayMs"/> there pulled
/// <c>UIBlazor.dll</c> into the controller, coverlet.MTP then excluded it as "already loaded in
/// the controller process", and the cobertura report came out with no <c>UIBlazor</c> package at
/// all — tests passed, the project was silently missing from coverage.
/// </para>
/// </summary>
public class TestSetup
{
    /// <summary>
    /// Headless-мок по умолчанию имитирует медленный тулз (10 s) — это удобно для ручной
    /// проверки UI, но неприемлемо для тестов: задержка попадает внутрь измеряемого интервала
    /// исполнения (start → result). Гасим её один раз для всего набора.
    /// <para>
    /// Второй глушитель — консоль: <see cref="ConsoleUtils.Writer"/> получает no-op, потому что
    /// негативные тесты законно пишут ERROR/WARN через <see cref="UiErrorLogger"/> и
    /// <c>VsBridge</c>, и полный стектрейс каждой ожидаемой ошибки уходил в вывод прогона.
    /// Глушится ШОВ, а не модель логов: <c>VsBridgeTests</c> читает собранные записи и
    /// продолжает их видеть. <c>Console.SetOut</c> здесь был бы гонкой — набор идёт
    /// параллельно (MaxThreads 16).
    /// </para>
    /// </summary>
    public TestSetup()
    {
        HeadlessMocker.DebugToolDelayMs = 0;
        ConsoleUtils.Writer = static (_, _) => Task.CompletedTask;
    }
}
