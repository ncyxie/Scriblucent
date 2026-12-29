using System.IO;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    /// <summary>Everything in the library, written into one file. What is open in the editors has been saved before.</summary>
    internal async Task BackUpAsync(string path)
    {
        // Only a library that has been read is known to be whole.
        foreach (var kind in Library.DocumentKinds.All) EnsureEditorStoreLoaded(kind);
        while (!HasReadEverything) await Task.Delay(50);
        SaveAllDashboardContent();
        if (!FinishSaving(TimeSpan.FromSeconds(10))) throw new IOException(Localization.LocalizationService.GetString("LibrarySaveFailed"));
        var (folder, settings) = (LibraryFolder, AppSettingsService.Load());
        var info = new BackupInfo(LibraryBackup.Format, DateTime.Now, Notes.Count(note => !note.Document.IsDeleted), FlashcardSets.Items.Count, Quizzes.Items.Count, MindMaps.Items.Count);
        await Task.Run(() => LibraryBackup.Create(folder, path, settings, info));
    }

    /// <summary>Unpacks a backup beside the library, to be put in its place or dropped (<see cref="DropRestore"/>).</summary>
    internal async Task<BackupDamage> UnpackBackupAsync(string path)
    {
        var folder = LibraryFolder;
        try { return await Task.Run(() => LibraryBackup.Unpack(folder, path)); }
        catch { DropRestore(); throw; }
    }

    internal void DropRestore()
    {
        try { LibraryBackup.Discard(LibraryFolder); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("Backup", error); }
    }

    /// <summary>Makes what was unpacked take the library's place when the app starts next, the library as it
    /// is now kept in a backup of its own.</summary>
    internal async Task ApproveRestoreAsync()
    {
        var folder = LibraryFolder;
        var before = Path.Combine(folder, LibraryBackup.OwnFolder, $"Before restore {DateTime.Now:yyyy-MM-dd HH.mm.ss}.zip");
        await BackUpAsync(before);
        await Task.Run(() => LibraryBackup.Approve(folder, before));
    }
}
