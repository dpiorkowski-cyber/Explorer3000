using Android.App;
using Android.Content;
using Android.OS;
using Android.Webkit;
using AndroidX.Core.Content;
using AUri = Android.Net.Uri;

namespace Explorer3000.Android.Services;

/// <summary>
/// Otwieranie i udostępnianie plików w innych aplikacjach. Adres content:// z FileProvidera (Resources/xml/file_paths.xml),
/// bo file:// jest zablokowany od Androida 7; odbiorca dostaje uprawnienie tylko do tego pliku.
/// </summary>
public static class FileOpener
{
    static string Authority => Application.Context.PackageName + ".files";

    static AUri UriFor(string path) => FileProvider.GetUriForFile(Application.Context, Authority, new Java.IO.File(path))!;

    public static string MimeOf(string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return ext.Length > 0 && MimeTypeMap.Singleton?.GetMimeTypeFromExtension(ext) is { } mime ? mime : "application/octet-stream";
    }

    /// <summary>Otwiera plik w aplikacji, którą wybierze system (albo użytkownik). Komunikat błędu albo null.</summary>
    public static string? Open(Activity activity, string path)
    {
        try
        {
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(UriFor(path), MimeOf(path));
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            activity.StartActivity(intent);
            return null;
        }
        catch (ActivityNotFoundException)
        {
            return L.T("Brak aplikacji, która otwiera ten rodzaj pliku.");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Systemowe „Udostępnij” dla plików (poczta, komunikatory, Bluetooth…). Komunikat błędu albo null.</summary>
    public static string? Share(Activity activity, IReadOnlyList<string> paths)
    {
        try
        {
            if (paths.Count == 0) return null;
            var uris = paths.Select(UriFor).ToList();
            var mimes = paths.Select(MimeOf).Distinct().ToList();
            var mime = mimes.Count == 1 ? mimes[0] : "*/*";
            Intent intent;
            if (uris.Count == 1)
            {
                intent = new Intent(Intent.ActionSend);
                intent.PutExtra(Intent.ExtraStream, uris[0]);
            }
            else
            {
                intent = new Intent(Intent.ActionSendMultiple);
                intent.PutParcelableArrayListExtra(Intent.ExtraStream, uris.Cast<IParcelable>().ToList());
            }
            intent.SetType(mime);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            activity.StartActivity(Intent.CreateChooser(intent, L.T("Udostępnij")));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
