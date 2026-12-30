# Task Manager Next

TMN for short: a task manager for Windows that holds still while you use it. Free and open source.

![The Programs page while a program takes the whole processor: TMN names it, with End beside it](docs/TabPrograms-Busy-Dark-1160.png)

- **It says what is slowing the PC down.** In plain words, with the programs that use the most right there and End beside each.
- **It remembers.** The Performance page still knows what slowed the PC down, when, and which programs were behind it, after it has passed.
- **Rows never jump.** Numbers change, places don't. Sorting happens when you click a heading or press F5, never by itself. While you point at the list, nothing appears or disappears under your mouse either.
- **One program, one row.** Chrome's 47 processes are one entry. Open the row if you want to see the parts, named in words: "Page or tab", "Graphics", `site\server.js --port 3000`.
- **End is always in the same spot**, on every row, and closes the whole program. Programs with windows get a moment to leave by themselves; if one seems to be asking you to save something, TMN waits and the same button becomes "End now". If it has unsaved work or belongs to Windows, the button asks once. Ended the wrong thing? "Open again" is right there.
- **It won't let you crash the PC.** Processes Windows can't live without have a lock instead of a button.

## Run it

Download [TMN.exe](https://github.com/aljaztajhman/tmn-downloads/releases/latest/download/TMN.exe) and open it. That one small file is everything: no installer, nothing else to install.

It isn't signed yet, so Windows may say that it doesn't know the publisher. Then press "More info" and "Run anyway", or [build it yourself](#build-it). On PCs with Smart App Control switched on, Windows may not let it run at all.

TMN runs without admin rights. When one action needs them, Windows asks for that action only. If you use that a lot, keep TMN in a folder only admins can change, such as `C:\Program Files\TMN`: anywhere else, another program running as you could swap the file before you say yes. To remove it, switch off what you enabled in its settings, then delete the file and `%APPDATA%\TMN`.

## Finding things

| You want to | Do this |
| --- | --- |
| Find a program | Just start typing |
| Find what uses a port | Type `:3000` |
| Find what is using a file or folder | Drop it on TMN |
| Find which program a window belongs to | Drag "Find by window" in the side panel onto the window |
| Open a program that isn't running | Type its name, like `regedit`, and press Enter (`Ctrl+Shift+Enter` as admin), or press `Ctrl+N` |
| Bring back the taskbar when it is gone | Open TMN; it notices and offers to start it |
| Stop a program from starting by itself | Select it and use the switch in the side panel, or open the Startup page |
| Keep a heavy program open, but out of the way | Press "Slow down" in the side panel |
| See what slows the PC down | Open TMN and look on the right |
| Know why it feels slow when nothing is busy | The same place: "Still feels slow?" |
| See what slowed the PC down earlier | Open the Performance page |
| See and switch what starts by itself | Open the Startup page |
| Make room for a game or a big job | Open the Optimize page and choose the program you need |
| Have that happen by itself | Save the choice as a setup on the Optimize page and switch it on |
| Make the PC ready sooner after you sign in | Measure a sign-in on the Startup page, switch off what it recommends, and measure again |

It follows Windows' light, dark and contrast themes, works without a mouse, and reads each row to a screen reader.

Keys: `Del` ends the selected programs, `Enter` shows their processes, `F5` sorts again, `Ctrl+N` opens a program, `Ctrl+F` searches, `Ctrl+1` to `Ctrl+4` switch pages.

Settings can keep TMN ready behind `Ctrl+Alt+Esc`, start it with Windows, or make `Ctrl+Shift+Esc` open it instead of Windows Task Manager. That last one puts a copy in `Program Files\TMN`, because everyone on the PC will run it. When you open a newer TMN, it offers to update that copy.

## More than a list

**Optimize** makes room for what you need now. Choose a program, and TMN closes the others that use up the PC. They are asked to close, so you can save, and one press brings them all back. It can also start by itself when a certain program opens.

![The Optimize page: what would be closed for a photo editor, and what stays open](docs/TabOptimize-Dark-1160.png)

**Performance** remembers what slowed the PC down in the last 7 days, and which programs were behind it.

![The Performance page: earlier slowdowns, with the programs behind them](docs/TabPerformance-Dark-1160.png)

**Startup** lists everything that starts without you, including services and scheduled tasks. It measures a sign-in, recommends what to switch off, and says how much sooner the PC is ready afterwards.

![The Startup page: what starts by itself, how much each one slows startup, and a switch for each](docs/TabStartup-Dark-1160.png)

The programs in these pictures are made up. [How it all works](docs/details.md) has the exact rules and limits.

## Updates

TMN looks for a newer version once a day and tells you with a small message and a dot on the settings button. Nothing is installed until you press Update. Then it downloads the new file, checks that it is exactly the published one, puts it in place of the old one and opens it. If the new one doesn't open, the old one comes back. To look, it reads one small text file from GitHub and sends nothing about you or your PC. You can switch it off in the settings. A copy that was installed with winget leaves updating to winget.

That check shows that the file arrived whole and is the one on the download page. It can't show who put it there: until TMN is signed, that rests on the GitHub account the downloads belong to.

The downloads are in a separate repository, [tmn-downloads](https://github.com/aljaztajhman/tmn-downloads), where TMN looks for updates.

## Privacy

TMN sends nothing about you or your PC. It goes online only to look for updates and to download one when you say so, both from GitHub, and you can switch the looking off. "Search the web" opens your browser with the program's name. What TMN remembers stays in `%APPDATA%\TMN`.

## Where it runs

Made for Windows 10 (version 1607 and later) and Windows 11. It uses the .NET Framework that is part of Windows. The same file is meant for 64-bit, 32-bit and ARM PCs.

Tested so far on one PC: Windows 11 Pro, 64-bit Intel. All tests also run there as a 32-bit program, and the keyboard and pointer tests with real input. **Not tested yet:** Windows 10, ARM, a real 32-bit Windows, everything behind an admin prompt (so also switching services), and measuring a real sign-in: the tests only pretend one.

## Build it

Nothing to install: the compiler is part of Windows. Get the code, open PowerShell in its folder, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1    # makes bin\TMN.exe
```

The code has to stay within C# 5 and .NET Framework 4.6.2, because that is what every supported Windows can build and run. The tests:

```powershell
.\test.ps1      # engine tests, 64-bit and 32-bit
.\uitest.ps1    # presses the real app's buttons; a few test windows appear briefly
.\tests\KeyTest.ps1     # real key presses; waits until nobody is using the PC
.\tests\HoldTest.ps1    # real mouse pointer; waits too
```

The tests only end programs they started themselves. `.\tools\Hidden.ps1 '.\verify.ps1'` runs them on a desktop you don't see, so you can keep working.

The code is in `src`: `Sampler` reads the PC, `Grouper` turns processes into programs and decides what is safe to end, `HeldOrder` keeps the list still, `Slowdowns` remembers what slowed the PC down, `Slower` holds programs back, `Relief` tells whether it helped, `Alarm` decides when to say something, `StartupNews` notices what is new at startup, `Optimize` decides what the programs you chose don't need, `Setups` notices when a saved choice should start, `Killer` ends things, and `UI` is the window.

## Licence

[MIT](LICENSE). Use it, change it, share it, build on it. Keep the licence text with it. There is no warranty.
