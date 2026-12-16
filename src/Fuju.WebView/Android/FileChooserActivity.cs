using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Webkit;
using AndroidUri = Android.Net.Uri;

namespace Fuju.WebView;

/// <summary>
/// A file input's document picker. A private, transparent activity receives the result independently of
/// the application's activity and its own pickers. Only a request ID crosses the activity boundary.
/// </summary>
[Activity(Exported = false, Theme = "@android:style/Theme.Translucent.NoTitleBar")]
internal sealed class FileChooserActivity : Activity
{
    private const string RequestKey = "request";
    private const int Pick = 1;

    // The callback belongs to one live WebView. Recreation of this activity preserves it, process death
    // does not. Two windows may have outstanding requests. All access is on the main thread.
    private sealed class Request(IValueCallback value, bool multiple, string[] types)
    {
        public IValueCallback Value { get; } = value;
        public bool Multiple { get; } = multiple;
        public string[] Types { get; } = types;
        public FileChooserActivity? Receiver { get; set; }
    }

    private static readonly Dictionary<string, Request> s_pending = [];
    private string? _id;

    internal static string? Choose(Activity host, IValueCallback callback, WebChromeClient.FileChooserParams parameters)
    {
        string id = Guid.NewGuid().ToString("N");
        try
        {
            var request = new Request(callback, parameters.Mode == ChromeFileChooserMode.OpenMultiple,
                AcceptTypes(parameters.GetAcceptTypes()));
            s_pending.Add(id, request);
            using var launch = new Intent(host, typeof(FileChooserActivity));
            launch.PutExtra(RequestKey, id);
            host.StartActivity(launch);
            return id;
        }
        catch (Exception e)
        {
            s_pending.Remove(id);
            Answer(callback, null);
            ReportUnexpected(e);
            return null;
        }
    }

    internal static void Cancel(string? id)
    {
        if (id is null || !s_pending.Remove(id, out Request? request))
            return;
        Answer(request.Value, null);
        if (request.Receiver is { } activity)
        {
            activity.FinishActivity(Pick);
            activity.Finish();
        }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _id = Intent?.GetStringExtra(RequestKey);
        if (_id is null || !s_pending.TryGetValue(_id, out Request? request))
        {
            Finish();
            return;
        }

        request.Receiver = this;
        if (savedInstanceState is not null)
            return; // Android will deliver the existing picker's result to this new instance.
        try
        {
            using var open = new Intent(Intent.ActionOpenDocument);
            open.AddCategory(Intent.CategoryOpenable);
            open.AddFlags(ActivityFlags.GrantReadUriPermission);
            open.SetType(request.Types.Length == 1 ? request.Types[0] : "*/*");
            if (request.Types.Length > 1)
                open.PutExtra(Intent.ExtraMimeTypes, request.Types);
            if (request.Multiple)
                open.PutExtra(Intent.ExtraAllowMultiple, true);
            StartActivityForResult(open, Pick);
        }
        catch (Exception e)
        {
            Complete(null);
            Finish();
            ReportUnexpected(e);
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode != Pick)
        {
            base.OnActivityResult(requestCode, resultCode, data);
            return;
        }

        try
        {
            AndroidUri[]? files = null;
            if (resultCode == Result.Ok && data is not null && _id is not null && s_pending.TryGetValue(_id, out Request? request))
                files = ReadDocuments(data, request.Multiple);
            Complete(files);
        }
        catch (Exception e)
        {
            Complete(null);
            ReportUnexpected(e);
        }
        finally
        {
            Finish();
        }
    }

    protected override void OnDestroy()
    {
        if (_id is not null && s_pending.TryGetValue(_id, out Request? request) && request.Receiver == this)
        {
            request.Receiver = null;
            if (!IsChangingConfigurations)
                Complete(null);
        }
        base.OnDestroy();
    }

    private void Complete(AndroidUri[]? files)
    {
        if (_id is not null && s_pending.Remove(_id, out Request? request))
            Answer(request.Value, files);
    }

    private static void Answer(IValueCallback callback, AndroidUri[]? files)
    {
        try
        {
            using var result = files is { Length: > 0 } ? Java.Lang.Object.FromArray(files) : null;
            callback.OnReceiveValue(result);
        }
        catch (Exception e)
        {
            AndroidWebViewBackend.Report(e);
        }
    }

    private static void ReportUnexpected(Exception error)
    {
        if (error is not (ActivityNotFoundException or Java.Lang.SecurityException))
            AndroidWebViewBackend.Report(error);
    }

    private static string[] AcceptTypes(string[]? accepted)
    {
        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string group in accepted ?? [])
        {
            foreach (string item in group.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string? mime = item.StartsWith('.') ? MimeTypeMap.Singleton?.GetMimeTypeFromExtension(item[1..].ToLowerInvariant()) : item;
                if (mime == "*/*")
                    return [];
                if (mime is not null && mime.IndexOf('/') > 0 && !mime.EndsWith('/'))
                    types.Add(mime.ToLowerInvariant());
            }
        }
        return [.. types];
    }

    private AndroidUri[] ReadDocuments(Intent data, bool multiple)
    {
        // Treat picker results as untrusted. Never forward file paths, our own providers or documents
        // for which the system did not grant this process read access.
        var files = new List<AndroidUri>();
        void Add(AndroidUri? uri)
        {
            if (uri?.Scheme != ContentResolver.SchemeContent || string.IsNullOrEmpty(uri.Authority) ||
                CheckUriPermission(uri, Process.MyPid(), Process.MyUid(), ActivityFlags.GrantReadUriPermission) != Permission.Granted ||
                PackageManager?.ResolveContentProvider(uri.Authority, 0)?.ApplicationInfo?.Uid == Process.MyUid())
                return;
            files.Add(uri);
        }

        if (data.ClipData is { ItemCount: > 0 } clip)
        {
            for (int i = 0; i < clip.ItemCount && (multiple || files.Count == 0); i++)
                Add(clip.GetItemAt(i)?.Uri);
        }
        else
        {
            Add(data.Data);
        }
        return [.. files];
    }
}
