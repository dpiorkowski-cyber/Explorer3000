namespace Explorer3000.Services;

/// <summary>
/// Linux: nazwa pliku to dowolne bajty. Zapisana w starym kodowaniu (np. CP1250 ze starego archiwum) nie jest
/// poprawnym UTF-8 - .NET zamienia wtedy złe bajty na U+FFFD i pod tak odczytaną nazwą na dysku nic nie ma, więc
/// elementu nie da się pokazać ani na nim działać. Panel takie elementy tylko liczy.
/// Jedna instancja na jedno wczytanie folderu; dla zwykłej nazwy koszt to samo szukanie znaku w tekście.
/// </summary>
public sealed class UnreadableNames
{
    const char Replacement = '\uFFFD';

    readonly string _folder;
    readonly Func<IReadOnlyList<MountEntry>> _mounts;
    bool? _skip;
    HashSet<string>? _present;

    public UnreadableNames(string folder) : this(folder, () => FileSystems.Mounts()) { }

    /// <param name="mounts">Tabela montowań (testy); czytana dopiero, gdy w folderze jest podejrzana nazwa.</param>
    internal UnreadableNames(string folder, Func<IReadOnlyList<MountEntry>> mounts)
    {
        _folder = folder;
        _mounts = mounts;
    }

    /// <summary>Ile elementów ma nazwę, której nie da się odczytać.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Element z wyliczenia folderu. True = ma nieczytelną nazwę: policzony, na liście go nie pokazujemy.
    /// Na dyskach sieciowych (gvfs, sshfs, NFS, SMB, chmura przez FUSE) nie liczymy - zawsze false.
    /// </summary>
    public bool Check(string name, string fullPath)
    {
        if (!name.Contains(Replacement)) return false;
        // Windows trzyma nazwy w UTF-16, tam problemu nie ma.
        if (_skip ??= OperatingSystem.IsWindows() || AnalysisWorker.LinuxDriveType(FsEntry.RealPath(_folder), _mounts()) == DriveType.Network)
            return false;
        // „�” może być też prawdziwym znakiem w poprawnej nazwie: wtedy plik pod nią jest. Gdy tak samo odczytuje się
        // kilka elementów, pod tą ścieżką widać tylko jeden - reszta to nieczytelne.
        _present ??= new HashSet<string>(StringComparer.Ordinal);
        if (!_present.Contains(name) && FsEntry.Exists(fullPath))
        {
            _present.Add(name);
            return false;
        }
        Count++;
        return true;
    }

    /// <summary>Wiersz w panelu, np. „3 pliki z nieczytelną nazwą”.</summary>
    public static string Text(int count) =>
        L.T($"{count} {L.Pl(count, "plik", "pliki", "plików")} z nieczytelną nazwą");

    /// <summary>Wyjaśnienie w dymku.</summary>
    public static string Explanation =>
        L.T("Te pliki i foldery mają nazwy w starym kodowaniu (np. CP1250 ze starego archiwum), dlatego nie ma ich na liście. Są na dysku, a nazwy poprawi np. program convmv.");
}
