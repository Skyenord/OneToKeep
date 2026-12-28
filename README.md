<h1 align="center">
  <img src="docs/logo.png" width="128" height="128" alt=""><br>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/OneToKeep.App/wwwroot/wordmark.png">
    <img src="src/OneToKeep.App/wwwroot/wordmark-light.png" width="330" alt="OneToKeep">
  </picture>
</h1>

<p align="center"><b>Find every copy. Keep the right one.</b></p>

OneToKeep is a free app for Windows and Mac that finds identical files on your drives, shows the copies side by side, and helps you remove the extra ones safely. It is made for family photos, videos, music and documents that were copied to many places over the years.

![The first screen: three places, and a squirrel that looks for copies in them](docs/find.jpg)

It works on your own computer. There is no account and no tracking, and it does not upload your files or their names.

https://github.com/user-attachments/assets/c347d1f9-c495-420b-be4c-b662c97d80d2

## What it does

- **Finds exact copies of any type of file, whatever they are called.** Files match by their full contents, so a copy is found under another name, in another folder, or on another drive. Photos that only look alike are not matched.
- **Searches one place or many.** Add any mix of drives and folders, and see every copy across all of them. Pause, or stop and continue later.
- **Shows copies side by side.** Photos, PDFs, text, sound and video. Play all copies of a video at the same time.
- **Suggests which copy to keep, and says why.** Use all suggestions with one click, or choose yourself. You can change the rules.
- **Understands whole folders.** When everything in a folder is also kept somewhere else, it suggests removing that folder as a whole. You can also merge two folders, or keep both.
- **Trims long videos without losing quality.** Cut off the part where someone forgot to stop the camera. [How it works](docs/guide.md#trim-a-video)
- **Cleans up in two steps.** Removed copies first go to a holding folder, where each one is checked. Emptying it is a separate step that only you can start. After 30 days the app reminds you, but it never empties it by itself.
- **Lets you go back.** Every choice can be undone from a list, and **Removed files** puts moved files back.
- **Light and dark mode.**

| Rows | Whole folders |
| --- | --- |
| ![Rows view with a suggestion for each copy](docs/rows.jpg) | ![A folder in which every file is also kept somewhere else, with one button to mark it](docs/folders.jpg) |

| Trim a video | Clean up |
| --- | --- |
| ![A video with two handles around the part to keep](docs/trim.jpg) | ![The folders that copies would leave, and one button to remove them](docs/cleanup.jpg) |

The files in the video and the pictures are made-up samples. Their photos and videos were made with AI.

## Get it

### Windows

1. Download the zip file from the [latest release](../../releases/latest). Most PCs need `win-x64`. Choose `win-arm64` for a PC with an ARM processor, such as a Snapdragon.
2. Extract the zip file, then start `OneToKeep.exe`. There is nothing to install.

You need Windows 10 or 11. The app shows its window with Microsoft Edge WebView2, which is part of Windows 11 and of most Windows 10 PCs.

The app is not signed with a paid certificate, so Windows may say "Windows protected your PC" the first time. To check that your download is the original, compare its fingerprint with the one in `SHA256SUMS.txt` on the release page:

```powershell
Get-FileHash .\OneToKeep-*-win-x64.zip
```

If they match, choose **More info**, then **Run anyway**. On a PC where Smart App Control is on, Windows blocks apps without a paid certificate, and this button is missing.

### Mac

1. Download the `.tar.gz` file from the [latest release](../../releases/latest). Choose `mac-apple-chip` for a Mac with an M chip, or `mac-intel-chip` for one with an Intel processor. **About This Mac**, in the Apple menu, shows which one you have.
2. Double-click the file to extract it, then move OneToKeep to your Applications folder and open it.

You need macOS 14 or newer. The app is not signed with a paid Apple certificate, so macOS blocks it the first time. Open **System Settings > Privacy & Security**, scroll down, and choose **Open Anyway**. To check your download first, compare its fingerprint with the one in `SHA256SUMS.txt`:

```bash
shasum -a 256 ~/Downloads/OneToKeep-*-mac-*.tar.gz
```

The Mac version runs the same automatic file-safety tests as the Windows version, on both kinds of Mac. It is new, so please [report](../../issues) anything that looks wrong.

### Update

Close the app and replace it with the new one. Your list and choices stay.

## Use it

1. **Find:** add your drives and folders, and start the search. Searching changes nothing.
2. **Choose:** select **Use all suggestions**, or select **Remove** on the copies you don't need. This only marks them.
3. **Clean up:** look at the files that will go, by folder, as a grid of pictures or as a list, then select **Remove**. For a small test, select **Remove just these** next to one folder. The rest stays marked.

Use your computer as normal for a while. If you miss something, open **Removed files** and put it back. When you are sure, select **Empty holding folder**. That is when space is freed.

The [guide](docs/guide.md) explains every screen, how suggestions work, and what to know about OneDrive and older videos. The [questions and answers](docs/faq.md) cover things like which files it works with and whether it can delete something by mistake.

## What keeps your files safe

- **One copy always stays.** The app refuses to mark the last copy for removal, however you click.
- **You see the full list first.** Nothing moves until you approve it.
- **Files are compared again right before each move.** If either copy changed or is missing, the file stays where it is.
- **Then every file is checked.** Each one in the holding folder is compared, byte by byte, with the copy that stayed. If that copy is missing or different, the file goes straight back.
- **Only checked files can be deleted.** The app asks first. When the check was more than a day ago, both copies are compared again right before.
- **Nothing is overwritten.** If a name is taken, the file gets a new name.
- **It is ready for a crash or power cut.** Every move is written to a log first, so files can still be put back.

## Where the app keeps its files

| What | Where | Can I delete it? |
| --- | --- | --- |
| Your list, choices, settings and move log | `%LOCALAPPDATA%\OneToKeep` | Yes, if no files are waiting in a holding folder. **Removed files** needs the log. |
| Previews of photos and videos | `%LOCALAPPDATA%\OneToKeep\cache` | Yes, while the app is closed. The oldest ones above 4 GB are removed when the app starts. |
| Files you moved | `OneToKeep Holding` on the same drive | Use **Removed files** in the app. |
| A helper file of the .NET runtime | `%TEMP%\.net\OneToKeep` | Yes, while the app is closed. |

On a Mac, the first folder is `~/Library/Application Support/OneToKeep`, and there is no helper file.

**To remove OneToKeep:** put back or delete the files that wait in a holding folder. Then delete the app and the folders in this table.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build OneToKeep.slnx
dotnet test OneToKeep.slnx
dotnet run --project src/OneToKeep.App
```

[CONTRIBUTING.md](CONTRIBUTING.md) explains the code, the safety rules and how to make a release. Ideas and problem reports are welcome. Please don't attach files from `%LOCALAPPDATA%\OneToKeep` or pictures with private file names.

## Licence

[MIT](LICENSE). Other components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
