using Android.App;
using Android.Content.PM;

namespace PdfViewer.Android;

/// <summary>
/// The activity "Open in new window" starts. It is the full viewer, but with the standard launch
/// mode: <see cref="MainActivity"/> is single-top, and Android delivers an intent for a single-top
/// activity to the instance on top (its OnNewIntent) even with
/// <c>FLAG_ACTIVITY_NEW_DOCUMENT | FLAG_ACTIVITY_MULTIPLE_TASK</c>, so the document replaced the
/// current one instead of getting a window of its own. Not exported: only this app starts it.
/// </summary>
[Activity(Label = "PDF Viewer (preview)", Exported = false, LaunchMode = LaunchMode.Multiple, ResizeableActivity = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
                           | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public sealed class DocumentWindowActivity : MainActivity
{
}
