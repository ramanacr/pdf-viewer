using System.Runtime.InteropServices.JavaScript;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using PdfViewer.Web;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The page's own scripts: canvas drawing, file reading, keyboard and scroll observation. Nothing else is loaded.
await JSHost.ImportAsync(PdfViewer.Web.Interop.CanvasInterop.ModuleName, "../js/viewer.js?v=12");
// Edit Text: the keyboard, pointer and drawing of a paragraph edited on the page.
await JSHost.ImportAsync(PdfViewer.Web.Interop.TextEditInterop.ModuleName, "../js/text-edit.js?v=1");

await builder.Build().RunAsync();
