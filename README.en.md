<p align="center"><img src="docs/images/flower.png" alt="" height="200"></p>
<h1 align="center">Busy Sunflower</h1>
<p align="center"><a href="README.md">Русский</a> · <b>English</b></p>

Shows what fills the disk and warns you when space is running out. A small Windows program that lives as a sunflower near the clock. It can look inside the disk of WSL too. It used to be called Disk Space Monitor.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/en/map-dark.png">
  <img src="docs/images/en/map-light.png" alt="The map of a disk: every file is a block, its area is its size, its colour is its kind" width="900">
</picture>

## How to use it

Press “Check the disk”. Every file becomes a block: the more space it takes, the larger the block, and the colour says what it is: video, programs, games, pictures.

- A click on a block or on a line below opens the folder. The way to it appears under the map: every part of it can be pressed, “Back” leads one folder up, and so does Backspace.
- The disks stand in the title of the window. If there are many, the rest are under “more”. Checking all disks at once, or as administrator, is under the arrow beside “Check the disk”.
- Under the map there are the name, the path and the size of what the mouse points at. To copy a path, click a block or a line with the right mouse button and choose “Copy the path”. The file stays chosen: move the mouse anywhere, the button below copies that very file. Ctrl+C copies what the mouse points at.
- “By type” lays the same map out in another way: video, programs, pictures and the rest, with the biggest files of the whole disk inside, wherever they lie. A click on “Video and sound” leaves only them. Small files of one type are one block.
- The map keeps itself up to date. Delete a folder or download a file, and it is seen in a few seconds, without checking the whole disk again. Only the changed folders are read. The WSL disk, external disks and most of the Windows folder are not followed, and what has changed while the program was closed is shown by a new check.
- The little sunflower at the foot of the window shows what happens to the disk now. A click on it opens “Changes”.
- The block of the WSL disk opens the map of what is inside.
- The program deletes and changes nothing, it only shows.

![The map by types of files](docs/images/en/types.png)

**“Changes”** show what has been added and what has been deleted in 10 minutes, half an hour, an hour or three hours. Seeds above the line are what has been written. Oil below it is what has been deleted, one bottle for a minute. Beside them are the folders where it happened, and on the map they stay bright. The sunflower grows seeds while the disk is written to and drops them when something is deleted. With the animation off there are plain bars instead. The history is kept in memory while the program is open.

![Changes of half an hour](docs/images/en/changes.png)

**While a disk is being read**, the map is a field of seeds. The sun goes over it, and flowers come up right behind it in the colours of the files just read. At the end the flowers become the blocks of files, the blocks draw together, and the names of the folders appear above them. The marks on the button of every disk show how much of it has been read, whichever map is open. The animation can be turned off: the progress is seen without it too.

![A disk is being read](docs/images/en/reading.png)

## The sunflower near the clock

With plenty of space it holds its head high. The less is left, the lower the head, and when space is about to run out, a red dot lights up. It never blinks.

- Point at it to see how much is left. A click opens the menu, a double click opens the map.
- When space gets short or goes fast, a hint appears near the clock. The limits can be changed.
- The cross only hides the window. “Exit” in the menu closes the program.

<img src="docs/images/en/menu.png" alt="The menu near the clock" width="300"> <img src="docs/images/en/hint.png" alt="A hint: 6 GB left" width="320">

## Installation

Download `BusySunflower-…-win-x64-setup.exe` from [Releases](https://github.com/IavnFGV/DirStat/releases) and run it. It needs Windows 10 or 11 (x64). No administrator rights are needed, .NET is inside. To look inside WSL it needs Python 3 there, which is usually present.

If you have Disk Space Monitor, close it first in its menu near the clock. The limits, the history and the maps will stay. If it started with Windows, Busy Sunflower will start now. The old folder of the program can be deleted afterwards.

## Settings

- **Disks:** how much is free, how fast it goes and for how long it will last. For WSL, who is writing to the disk now and which folders are the largest.
- **Work:** the start with Windows, hints, WSL and the limits.
- **Look:** light or dark, colours, language (Russian or English, changes at once), animation. At the very bottom is “Reset settings”: everything becomes as at the first start.

![Disks](docs/images/en/disks.png)

The data are in `%LOCALAPPDATA%\DiskSpaceMonitor`. They stay when the program is updated or removed. A broken file of settings is kept aside, and the program opens with the usual ones.

## Updates and feedback

- **Update:** the installed version, the new one, what has changed, and the button to update. The program asks GitHub for the list of versions after the start, once a day and when you open this page. Its own check can be turned off there. It downloads only when you press the button.
- **While an update is installed**, there is no installer window. A small window takes its place: a sunflower grows out of a seed, with the percentage beside it. If it fails, the program opens again, says why and offers to send a report.
- **Write to the developer:** a message goes only when you press the button, and you see everything in it first. If it cannot be sent, the archive is saved to the disk.
- **If the program has crashed**, a window opens at once where you can update or write to the developer. If it hangs, the same window appears when you start it again.
- **The journal** has the starts of the program, the chosen settings, the versions of Windows and WSL, the sizes of the screens, the times of the disk checks and errors. It has no names of files, folders or disks. The maps of the disks are never sent.
- **On the network** the program talks only to GitHub and to the feedback server of the author.

<img src="docs/images/install.png" alt="How much is installed: from a seed in the ground to a flower" width="800">

## Why Sunflower

The seeds of a sunflower lie in spirals with almost no gaps, and files on the map of a disk are packed just as tightly. There is also the myth of Clytie, who never took her eyes off the sun and became a flower. In Ovid it is a heliotrope; the sunflower came from America and took its place in later retellings. The program keeps its eyes on the disk in the same way. Its heroes are the seeds.

It grows in the [Busy Garden](https://github.com/IavnFGV/busy-garden), a family of small programs by one author.

The code, how to build it and its parts are described in the [Russian README](README.md#разработка). Licence: [AGPL-3.0](LICENSE).
