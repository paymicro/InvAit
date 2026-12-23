using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ToolCore;

/// <summary>
/// Windows Job Object для ОДНОГО запуска процесса — способ убить всё дерево, не адресуя его
/// по PID.
/// <para>
/// Почему не <c>taskkill /T /F /PID</c>. Он обходит дерево по СНИМКУ родительских номеров на
/// момент вызова, поэтому (а) внук, чей родитель уже вышел, из дерева недостижим и выживает, и
/// (б) номер мог быть переиспользован ОС: <c>taskkill</c> убил бы чужое дерево. Job Object
/// держит ХЕНДЛЫ процессов в ядре, поэтому ни одна из двух проблем не возникает: убийство идёт
/// по хендлу, а не по номеру.
/// </para>
/// <para>
/// Job строго ЛОКАЛЬНЫЙ для вызова. Общий job на процесс хоста убивал бы соседние вызовы
/// инструмента: батч из трёх bash-команд терял бы две при таймауте одной.
/// </para>
/// <para>
/// <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> НЕ выставляется намеренно. Закрытие хендла
/// происходит и на нормальном выходе, а фон, запущенный пользователем намеренно
/// (<c>npm run dev &amp;</c>), умирать вместе с оболочкой не должен. Убийство — только явный
/// <see cref="Terminate"/> на таймауте или отмене.
/// </para>
/// <para>
/// ИЗВЕСТНОЕ ОКНО: <c>AssignProcessToJobObject</c> включает в job только САМ процесс, а не
/// уже созданных им потомков. Между <c>Process.Start()</c> и назначением есть промежуток,
/// в котором <c>sh</c> успевает форкнуть — такой внук в job не попадёт и при
/// <see cref="Terminate"/> выживет. Закрыть окно полностью можно только через
/// <c>CREATE_SUSPENDED</c> + assign + resume, а <c>Process.Start</c> этого не даёт.
/// </para>
/// </summary>
internal sealed class ProcessJob : IDisposable
{
    private IntPtr _handle;

    private ProcessJob(IntPtr handle) => _handle = handle;

    ~ProcessJob() => Dispose();

    public bool IsValid => _handle != IntPtr.Zero;

    /// <summary>
    /// Создаёт job и помещает в него <paramref name="process"/>.
    /// <para>
    /// Возвращает <c>null</c>, когда job недоступен: не Windows, <c>CreateJobObject</c> не дал
    /// хендл, или <c>AssignProcessToJobObject</c> отказал (вложенные job'ы запрещены на старых
    /// Windows, нет прав). Молча продолжать нельзя — вызывающий обязан знать, что дерево не под
    /// контролем, и уйти в фолбэк.
    /// </para>
    /// </summary>
    public static ProcessJob? TryCreate(Process process, ILogger logger)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return null;

        // Процесс, вышедший до назначения, убивать нечем — и это НЕ отказ job'а, поэтому без
        // WARNING: иначе каждая быстрая команда (`echo`) писала бы предупреждение в лог.
        try
        {
            if (process.HasExited)
                return null;
        }
        catch
        {
            return null;
        }

        var job = IntPtr.Zero;
        try
        {
            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                logger.Log($"CreateJobObject failed (Win32 error {Marshal.GetLastWin32Error()}); " +
                           "falling back to taskkill.", "WARNING");
                return null;
            }

            // process.Handle бросает, если процесс уже вышел — тогда и убивать нечего.
            // Это НЕ отказ job'а, поэтому без WARNING: иначе каждая быстрая команда (`echo`)
            // писала бы предупреждение в лог.
            if (!AssignProcessToJobObject(job, process.Handle))
            {
                var error = Marshal.GetLastWin32Error();
                CloseHandle(job);
                logger.Log($"AssignProcessToJobObject failed (Win32 error {error}); " +
                           "falling back to taskkill.", "WARNING");
                return null;
            }

            return new ProcessJob(job);
        }
        catch (InvalidOperationException)
        {
            // Гонка: процесс вышел между проверкой HasExited и обращением к Handle.
            // Убивать нечего, и это не отказ механизма — без WARNING.
            if (job != IntPtr.Zero)
                CloseHandle(job);

            return null;
        }
        catch (Exception ex)
        {
            if (job != IntPtr.Zero)
                CloseHandle(job);

            logger.Log($"Job Object setup failed: {ex.Message}; falling back to taskkill.", "WARNING");
            return null;
        }
    }

    /// <summary>
    /// Убивает всё, что находится в job'е, включая внуков, чей родитель уже вышел.
    /// </summary>
    public bool Terminate()
    {
        if (_handle == IntPtr.Zero)
            return false;

        return TerminateJobObject(_handle, 1);
    }

    /// <summary>
    /// Закрывает хендл. Без <c>KILL_ON_JOB_CLOSE</c> это НЕ убивает процессы — они просто
    /// перестают быть под наблюдением job'а.
    /// </summary>
    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
            return;

        CloseHandle(_handle);
        _handle = IntPtr.Zero;

        // Хендл уже закрыт — финализатору делать нечего.
        GC.SuppressFinalize(this);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
