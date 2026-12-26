using System.Diagnostics;
using System.Runtime.InteropServices;
using Photino.NET;
using PhotinoApp;
using PhotinoApp.Host;
using Shared;

var app = new PhotinoApplication();

using var logger = new FileLogger(HostPaths.LogFile());
logger.Log($"Standalone host starting. Log: {logger.Path}");

var dispatcher = new RequestDispatcher(logger);

var window = new PhotinoWindow();
var bridge = new WebMessageBridge(window, dispatcher, logger);

window
    .SetTitle("InvAit chat")
    .SetUserDataFolder(HostPaths.ProfileRoot())
    .SetUseOsDefaultSize(false)
    .SetSize(1280, 800)
    .SetResizable(true)
    .Center()
    .SetUserAgent($"{Constants.Name}/{Constants.Version}")
    .SetIgnoreCertificateErrorsEnabled(true)    // работает только на старте
    .SetWebSecurityEnabled(false)               // работает только на старте
    .RegisterCustomSchemeHandler("app", (sender, scheme, url, out contentType) =>
     {
         contentType = "text/plain";
         try
         {
             var uri = new Uri(url);
             var relativePath = uri.AbsolutePath.TrimStart('/');
             if (string.IsNullOrEmpty(relativePath))
                 relativePath = "index.html";

             var root = Path.Combine(AppContext.BaseDirectory, "UI/wwwroot");
             var filePath = Path.Combine(root, relativePath);

             if (!File.Exists(filePath))
             {
                 // SPA-fallback — ТОЛЬКО для путей без расширения (клиентские маршруты Blazor).
                 // Отдавать index.html на отсутствующий .wasm или .js нельзя: Blazor получит
                 // HTML вместо скрипта и упадёт с ошибкой MIME, которая настоящую причину
                 // (неудавшаяся публикация UI) не называет.
                 if (Path.GetExtension(relativePath).Length != 0)
                 {
                     // WARN, а не ERROR: часть таких запросов — штатные 404 из CSS Radzen
                     // (шрифты, которых нет в публикации), и они были бы в логе на каждом
                     // запуске. ERROR остаётся за тем, что ломает загрузку UI целиком.
                     logger.Log($"UI resource not found: '{relativePath}' (root: {root}).", "WARN");
                     return null;
                 }

                 filePath = Path.Combine(root, "index.html");
                 if (!File.Exists(filePath))
                 {
                     logger.Log($"UI is not published: '{filePath}' is missing. Rebuild the project.", "ERROR");
                     return null;
                 }
             }

             contentType = Helpers.GetMimeType(filePath);
             return File.OpenRead(filePath);
         }
         catch (Exception ex)
         {
             // Исключение из этого колбэка уносит процесс: он вызывается из нативного кода.
             logger.Log($"Serving '{url}' failed: {ex}", "ERROR");
             return null;
         }
     })
    // Обработчик возвращает управление немедленно: разбор и исполнение запроса уходят
    // в Task.Run, ответ приходит отдельным сообщением (см. WebMessageBridge).
    .RegisterWebMessageReceivedHandler((sender, message) =>
    {
        bridge.OnMessage(message.Message, message.Uri);
        // если BasicEnum.UIReady, то выбирать папку для работы
        // var workspace = window.ShowOpenFolderAsync("Select workspace");
        // и подгружать Rolsyn если в ней есть sln, slnx или csproj
        // MSBuildWorkspace.Create().OpenSolutionAsync(...) - для работы поиска по референсам
        // если папку не выбрали, то не подгружать
    })
    // Клик по ссылке в ответе модели увёл бы всё окно на внешний сайт — адресной строки и
    // кнопки «назад» здесь нет, вернуть UI можно было бы только перезапуском. Открываем
    // внешние адреса системным браузером, как это делает хост Visual Studio.
    .RegisterNavigationStartingHandler((sender, e) =>
     {
         if (IsUiUrl(e.Uri))
             return;

         e.Cancel = true;
         OpenExternally(e.Uri, logger);
     })
    .RegisterNewWindowRequestedHandler((sender, e) => OpenExternally(e.Uri, logger))
    .RegisterWebViewAttachFailedHandler((sender, e) =>
     {
         // Без этой строки пользователь получает пустое окно, а в логе нет ни слова о причине.
         var reason = Marshal.GetExceptionForHR(e.ErrorCode)?.Message ?? "unknown error";
         logger.Log($"WebView attach failed (0x{e.ErrorCode:X8}): {reason}", "ERROR");
     })
    .RegisterClosedHandler((sender, _) => logger.Log("Window closed."))
    .Load(new Uri($"{WebMessageBridge.UiOrigin}/index.html"));

return app.Run(window);

// Адрес собственного UI — единственная навигация, которую пускаем внутрь окна.
static bool IsUiUrl(Uri? uri)
    => uri is not null
       && string.Equals(uri.GetLeftPart(UriPartial.Authority), WebMessageBridge.UiOrigin, StringComparison.OrdinalIgnoreCase);

// Открывает адрес системным браузером. Сбой открытия не должен ронять окно.
static void OpenExternally(Uri? uri, FileLogger logger)
{
    if (uri is null || !uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https"))
        return;

    try
    {
        Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
    }
    catch (Exception ex)
    {
        logger.Log($"Opening '{uri}' externally failed: {ex.Message}", "WARN");
    }
}
