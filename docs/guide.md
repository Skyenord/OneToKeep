# Guide to OneToKeep

- [Find](#find)
- [Choose](#choose)
- [Trim a video](#trim-a-video)
- [Clean up](#clean-up)
- [Removed files](#removed-files)
- [How it suggests what to keep](#how-it-suggests-what-to-keep)
- [Good to know](#good-to-know)

## Find

Add one or more drives and folders. OneToKeep looks for copies inside each place and across all of them.

Two files are copies only when their full contents have the same SHA-256 fingerprint. Names, dates and folders don't matter. A photo that was resized, edited or sent through a chat app has different contents, so it is not a copy.

You can pause, or stop and continue later. A second search of the same places is faster, because files that did not change are not read again.

## Choose

**Use all suggestions** marks every extra copy that you have not decided yet, and shows you the list. It never changes what you chose by hand, and it leaves a copy on the same drive for each file. You can undo it in one step, or later with **Clear suggested marks**.

To choose yourself, select **Remove** on the copies that you don't need. All others stay. **Remove** only marks the copy: nothing moves until step 3, and nothing is deleted until you empty the holding folder. Select a marked copy again to take the mark off.

The button on each copy shows what is going on:

- **Remove:** the copy is not marked, so it stays.
- **Remove, suggested:** the copy is not marked, but the app suggests to remove it. **Use all suggestions** would mark it.
- **Will be removed:** the copy is marked and goes in step 3.

You see every copy on every drive. A copy with the label **suggested backup** is on another drive than the copy to keep. The app does not suggest removing it, but you can.

When you mark a copy in **Rows** or in the large view, the other copies of that file are set to stay, except a copy that is still suggested for removal. For the usual case, **Remove the suggested copies** marks all suggested copies of one file, and **Keep all copies** keeps every one. One copy always has to stay.

There are several ways to look at the same copies:

- **Easy folders:** whole folders that are also saved somewhere else, decided with one click.
- **Rows** and **Gallery:** every item with all of its copies.
- **More > Folder by folder:** remove a folder's copies, merge it into another folder, or keep both. A merge moves the files that are left, except copies that you chose to leave.
- **More > Only in temporary folders:** files whose only copies are in temporary folders. Choose where they belong. This is only there when you have such files.
- **More > One by one:** a large view of each item that you have not decided yet.

Select a picture to compare its copies in full size. Videos can play side by side, all at once. **Show in File Explorer** opens a copy's folder with that file selected. In this view, `←` and `→` go to the next item, `A` marks the suggested copies for removal, and `K` keeps every copy.

**Explore this folder** shows everything in a folder, also files that have no copy.

**Undo** takes back your last choice. The arrow next to it lists all choices, so you can look at one before you undo it. After a clean-up, the list still has the choices for files that did not move.

**Your choices are saved as you make them.** You can close the app at any time, and the next start shows where you were. The list of changes to undo starts new each time. To begin again, select **Clear all choices** on the **Find** page. It takes off every mark, trim and folder choice, but keeps the list and your suggestion rules.

## Trim a video

Trimming keeps one part of a video and leaves out the rest, for example the minutes after someone forgot to stop the camera.

1. Select a video to compare its copies, then choose **Trim video**.
2. Drag the two handles, or play the video and choose **Start here** and **End here**.
3. Choose **Use this trim**. The video is trimmed when you clean up.

![A video with two handles around the part to keep](trim.jpg)

What you should know:

- **The quality stays the same.** Pictures and sound are copied as they are and not converted again. The date, the place and other details stay too.
- **The file gets smaller** by about the part you cut. The app shows the new size before you decide.
- **It may start a little earlier than you chose.** Without converting, a video can only start at certain pictures. Most videos have one about every second. The app shows the exact start.
- **Every copy that stays gets the same trim.**
- **The full video is kept.** It waits in the holding folder, and **Removed files** puts it back. The part you cut away is saved nowhere else, so deleting full videos is a step of its own.
- **It works for** MP4, MOV and M4V videos that play in the app and have at least one copy. If a video is stored in a way that the app does not fully understand, it says so and leaves the video alone.

## Clean up

![The files that will be removed, shown as a grid of pictures](cleanup-grid.jpg)

This page shows every file that will be removed, and where the kept copies are. Before the button works, the app makes sure that each file is still in its place.

There are three ways to look at the files:

- **By folder:** every folder that copies will leave, the largest first, with a few pictures of each. **Show the files** shows all of them.
- **Grid:** all files as pictures.
- **List:** one line for each file, with a small picture and both full paths.

Click a picture to compare its copies.

- **Remove** starts with everything that is marked.
- **Remove just these**, next to a folder, starts with the marked copies in that folder. The rest stays marked. This is a good first test.
- **Don't remove**, on a file, takes only that file off the list. It is set to stay.
- **Don't remove these**, next to a folder, takes those copies off the list. They are set to stay. If the folder was going to be merged, that is cancelled too.

Then this happens:

1. Both copies are compared, and the one to remove moves to the holding folder.
2. Each file in the holding folder is compared with the copy that stayed. If something is wrong, it goes back.
3. Videos are trimmed, and each new video is compared with its original.
4. Folders that ended up empty are removed.

Every file is read in full, so hundreds of gigabytes can take hours. You can stop at any time and carry on later.

The holding folder is named `OneToKeep Holding` and is on the same drive as the files. Files from your user folder go to `C:\Users\you\OneToKeep Holding`, others to the top of the drive. It has a text list of where each file came from.

## Removed files

![A finished clean-up with buttons to put files back or empty the holding folder](putback.jpg)

**Removed files**, at the top, lists every clean-up. You can put back all of it, or only some files, even after a crash or power cut.

**Open in File Explorer** shows the holding folder itself. The files are there under their old names and folders. To put something back, use **Removed files** and not File Explorer, so that it goes to its old place.

Removed copies still use space while they wait. When you are sure that nothing is missing, select **Empty holding folder**. It asks once, deletes only files that passed the check, and can't be undone. When the check was more than a day ago, each file is compared with its kept copy again, so this can take a while. Full-length videos have a button of their own.

You can do this whenever you want. When copies have waited for 30 days, the app reminds you at the next start. **It never deletes anything by itself.**

## How it suggests what to keep

You can change these under **Suggestion rules**, behind the gear. Rules change suggestions, never your decisions.

1. A copy in one of your **folders to keep** comes first.
2. A copy in a folder with a **temporary word** in its path, such as "to sort" or "new folder", is the first one it suggests to remove.
3. A folder with a real name, such as "Wedding", wins over a camera folder, such as "DCIM" or "101MSDCF".
4. **Folders are judged as a whole.** When every file in a folder also exists in other folders on the same drive, all of that folder is suggested for removal, instead of half of it and half of its twin. A folder with even one file that exists nowhere else is never suggested as a whole.
5. After that it prefers normal names over "photo (1)" or "photo - Copy", a copy in the folder of its year, and the older file.
6. **Copies on another drive are treated as backups**, so one copy on each drive is not suggested for removal. It is still shown, with the label **suggested backup**, and you can remove it yourself. Two partitions of one disk count as two drives.

## Good to know

- **OneDrive and similar services:** moving a file out of a synced folder also removes it from the cloud and your other devices. Files that are only in the cloud are skipped.
- **Several names for one file:** a file with several names on the disk (hard links) counts as one file and is never moved.
- **Hidden extra data:** Windows can attach small notes to a file, for example where it was downloaded from. Only the contents are compared. When you empty the holding folder, the notes of the removed copy go with it.
- **An unplugged drive:** if a drive is missing or disconnects during a search, the search stops, and your list and choices stay as they were.
- **Look-alike names:** if two names in one folder differ only in capital letters, Windows can mix the files up, so neither is touched.
- **Skipped files:** links, empty files, and Windows and program folders. Files that can't be read are listed after the search.
- **Older videos**, such as AVI and MPG, play as a small preview that Windows makes. If Windows can't read one, **Play in Windows** opens it in your usual player.
- **Lists:** save a list of results from the gear menu, and open it later or on another PC. It contains your file names.
- **On a Mac:** libraries of Photos, iMovie and similar apps are left alone. Drives with the Windows format NTFS can be searched, but not changed. The holding folder is in your home folder, or at the top of another drive.
- **No window on Windows?** The app shows its pages with Microsoft Edge WebView2, which Windows 11 includes. If it is missing, the app offers to open Microsoft's download page.
