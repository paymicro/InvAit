using Photino.NET;
using PhotinoApp;

var app = new PhotinoApplication();

var userDataFolder = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "InvAitChatAppWebView2");

var window = new PhotinoWindow();
window
    .SetTitle("InvAit chat") 
    .SetUserDataFolder(userDataFolder)
    .SetUseOsDefaultSize(false)
    .SetSize(1280, 800)
    .SetResizable(true)
    .Center()
    .RegisterCustomSchemeHandler("app", (sender, scheme, url, out contentType) =>
     {
         var uri = new Uri(url);
         var relativePath = uri.AbsolutePath.TrimStart('/');
         if (string.IsNullOrEmpty(relativePath))
             relativePath = "index.html";

         var filePath = Path.Combine(AppContext.BaseDirectory, "UI/wwwroot", relativePath);

         if (!File.Exists(filePath))
         {
             // Fallback на index.html для поддержки клиентского роутинга Blazor (SPA)
             filePath = Path.Combine(AppContext.BaseDirectory, "UI/wwwroot", "index.html");
         }

         contentType = Helpers.GetMimeType(filePath);
         return File.OpenRead(filePath);
     })
    .RegisterWebMessageReceivedHandler((sender, message) =>
    {
        var window = (PhotinoWindow)sender!;
        var response = $"Received message: \"{message}\"";

        window.SendWebMessage(response);
    })
    .Load(new Uri("app://blazorui.local/index.html"));

app.Run(window);

