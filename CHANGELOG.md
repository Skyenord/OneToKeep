# Changelog

This file follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and version numbers follow [Semantic Versioning](https://semver.org).

## Unreleased

- No empty folders stay in `OneToKeep Holding` when a file could not be moved, or when the check puts every file back.
- When the app was closed right after the last file left the holding folder, it removes the empty folders at the next start.

## 0.3.0

- The **Clean up** page shows pictures of the files that will be removed, in three views: **By folder**, **Grid** and **List**. The app remembers the view you used last.
- **Don't remove**, on each file, takes just that file off the list.
- The page stays where it was when you take something off the list.

## 0.2.0

- **A version for Mac**, for macOS 14 and newer, on Apple and Intel chips.
- Choices made right before the window is closed are saved. Before, some could be lost.
- **Clear all choices**, on the **Find** page, takes off every mark, trim and folder choice. You can undo it.
- The **Find** page shows your saved choices also when you made them all by hand.
- Copies of a video stay closer in step when they play together, and pictures line up when copies are compared.
- A list that was saved on another system is refused with a clear message.
- Long folder names no longer run under the buttons in **Easy folders**.

## 0.1.1

- Shows every file that has a copy, also when each drive has only one. Before, those files were hidden behind a filter.
- Labels a copy on another drive as a suggested backup. You can remove it like any other copy.
- **Explore folder** and **Folder by folder** also offer to remove files whose other copy is on another drive.
- Adds a page with questions and answers.

## 0.1.0

First version.

- Finds exact copies in one or more drives and folders, under any name.
- Compares copies side by side, and plays videos together.
- Suggests which copy to keep, with rules you can change, and marks all suggestions with one click.
- Finds folders that are only a copy, and decides whole folders at once: remove, merge, or keep both.
- Trims MP4 and MOV videos without converting them.
- Moves extra copies to a holding folder, all at once or one folder at a time, and checks each one.
- Deletes only when you empty the holding folder. It reminds you after 30 days, and never does it by itself.
- Puts files back, also after a crash.
- Stops a search when a drive is unplugged, and keeps the list and the choices.
