# How TMN works, page by page

The short version is in the [README](../README.md).

## What starts by itself

The Startup page lists everything that starts without you: sign-in entries, services (also the ones that come minutes later or only when something asks for them), scheduled tasks and store apps, all under the program they belong to. Your hardware's helpers, drivers and Windows' own parts are listed too, but can't be switched there. Switching something off deletes nothing and can be undone. TMN remembers how a service was set, so switching it on puts it back exactly that way.

For well-known programs the page says what they do at startup and what you miss when they are off. It says nothing about programs it doesn't know.

When a program adds itself, TMN tells you and marks it as new for a week. It compares the list a minute after it opens and every six hours while it runs, and whenever you open the page. The first time it only learns what is there. That list stays on the PC, in `%APPDATA%\TMN\startup.txt`.

To see what each program costs at startup, press "Measure next sign-in". At that sign-in a small copy of TMN adds up, for five minutes, the processor time and the reading and writing of every startup program in its first minute. It also names programs that are on no list but were started by a part of Windows. A program that has already closed before TMN starts can't be measured. "Slows your sign-in" means at least 2 seconds of processor time or 200 MB read or written; that line is TMN's own, and the numbers are always beside it. Windows keeps its own measurements for admins only, so TMN doesn't use them.

It also finds out how long the PC stayed busy after you signed in: until neither the processor (30%) nor the disk (50%) was busy for ten seconds in a row. Then it recommends what to switch off: only well-known programs that slow the sign-in and that you can open yourself when you need them. For anything else that slows it it says that you have to judge. After you switched something, measure once more, and the page says how much sooner the PC was ready. It compares only two sign-ins of the same kind, so never one right after a restart with one that wasn't, and calls a difference under five seconds "about as fast".

## Optimize for what you need now

On the Optimize page, choose one or more open programs. TMN lists the others that use up the PC, with a switch and a reason for each, and closes the ones that are switched on when you press the button. Nothing is closed before that.

- **Programs are asked to close**, never just killed: one with a window can ask you to save, and one beside the clock is told what Windows tells it before a shutdown. If a program asks you something or refuses, it stays open and the page says so.
- **Some stay open unless you switch them on:** whatever started your program, was started by it, talks to it or comes from the same maker, programs with unsaved work, ones using the microphone or camera, jobs on a command line, game stores, hardware helpers, file sync, backup, VPN and remote control. Firefox too, because it only opens its tabs again if its own settings say so. Windows itself and security software are never on the list.
- **Services are stopped, not switched off.** TMN never changes how they start, so a restart of the PC brings them all back. This needs admin rights. If you say no, only the programs are closed, and TMN never asks for them by itself.
- **"Bring everything back"** opens the programs again and starts the services. TMN keeps the list in `%APPDATA%\TMN\optimize.txt`, so that works after a restart too. Browsers that are built on Chromium are asked for their tabs; private windows are gone. When the program you chose closes, TMN offers to bring the rest back, or does it by itself if you switch that on.
- **"Save as a setup"** keeps the choice under a name, such as Gaming. Switch a setup on and it starts when one of its programs opens. TMN has to be running for that, minimized is enough. A small window in the corner counts down 15 seconds, so you can say "Not now"; during a full-screen game it stays away. A setup closes only what the page itself suggests, minus what you chose to keep open, never asks for admin rights, and brings everything back when its program closes.
- **It says what was gained.** 45 seconds later TMN adds up the memory and processor time that stayed free. What was open again by then, or used next to nothing, gained nothing: the page says so and doesn't suggest that program again. You can still switch it on yourself.

## Did it help?

After you end or slow something down, TMN compares the PC before and about ten seconds after, and says what changed: "After ending X, the processor went from 98% to 30%." It says so too when nothing much changed.

"Open again" stays at the top for about a minute after that. Until TMN is closed, the last five programs you ended are also under "Ended recently", and `Ctrl+Z` opens the last one again.

## Who is named at the top

TMN names one program only when that is fair: it takes at least 40% of a very busy processor (and a quarter of all of it), a quarter of a nearly full memory, or half of what a very busy disk does. A program that stopped responding is named too. Otherwise TMN says what is short, and that no single program is behind it. A busy graphics card is how games are meant to run, so nobody is blamed for that.

While something is short, the large figure and the rows show that reading, for example memory. The order stays as you sorted it. Press another reading and yours stands.

## Unsaved work

End asks a program with a window to close, exactly as its own X does. If the program is known to have unsaved work, or is still open after a moment, TMN doesn't end it. It says what isn't saved when the window's title tells, brings the window to the front if you want, and offers "End without saving" as a separate button. TMN recognises unsaved work by the marks programs put in their window title, such as a star. A program that shows none can't be recognised, but it still gets the chance to ask. One without a window, or one that no longer responds, can't ask: then only "End without saving" ends a program with such a mark.

## Light on the PC

While its window is open, TMN goes first in line for the processor, like Windows Task Manager, so it opens and answers even when other programs take everything. Minimized, it waits its turn.

TMN's own use is tested before every release, against fixed limits. On the test PC, 2.0 takes about 35 MB of memory and 0.2 to 0.4% of the processor while its window is open. Minimized, it settles at about 15 MB within a few minutes and uses less than 0.05%. Looking for new startup programs takes about one second of processor time, four times a day. It draws its window without the graphics card, which saves about 20 MB. While minimized it also hands memory it isn't using back to Windows, which can take it for other programs; TMN reads it back when you open the window again.

## Still feels slow?

When neither the processor, the memory, the disk nor the graphics card is short, TMN looks at a few other things and shows those that stand out: a nearly full Windows drive (less than 15 GB and less than 15% free), two weeks or more without a restart, an update that waits for one, battery saver, and memory that filled up more than once in the last 7 days. If nothing stands out, it says what it looked at. All of it is read on the PC, without admin rights. TMN doesn't test the internet connection.

## Slowdowns

The Performance page shows what slowed the PC down earlier, and below that the last minutes in graphs. TMN writes down when the processor, the disk or the graphics card was very busy or memory almost full for about 20 seconds or longer, and when a program stopped responding. Each entry names up to three programs with their average share, and End is beside those that still run. When the programs named explain less than half of it, the entry says so. A program that was behind at least three slowdowns, and at least half of all of them, is named on top. Games and video using the graphics card don't count there.

It can only see this while it is running. While its window is minimized, the PC is locked, or the window is closed with "Keep watching after I close it" on in the settings, it looks every five seconds (every ten on battery) instead of every second. That took about 0.02% of the processor on the test PC. The list goes back 7 days and stays in one file on the PC, `%APPDATA%\TMN\slowdowns.txt`.

While its window is minimized or closed to the background, TMN also tells you when one program keeps the processor or the disk busy, or fills the memory, for three minutes or longer. Click the message to get to that program, with End and "Slow down" beside it. It stays quiet during games, films, presentations and Windows' quiet times, when nobody is at the PC, and about the program you are using. It mentions the same program at most once in four hours, and says at most one thing in half an hour. You can switch it off in the settings.

## Look back

Below the slowdowns, the Performance page has a chart of each of the last 7 days. Click a moment, or move along it with the arrow keys, to see which programs used the PC in that minute. End is beside those that still run. Clicking the time of a slowdown leads to the same place.

TMN keeps one average for each minute, with the programs that used the most. A minute in which TMN wasn't running is a gap. The files are `%APPDATA%\TMN\past-<day>.dat`, one a day, and are deleted after 7 days. A day with 80 busy programs in every minute came to 472 KB; an ordinary one is smaller. "Forget all of it" deletes them at once.

## Where the memory is

The programs in a list never add up to the memory in use. TMN shows the rest too: what Windows compressed, what Windows itself and its drivers hold, what several programs share, the files Windows keeps in case they are needed again, and what is empty. "Shared" is what remains when everything that can be measured is subtracted, so the parts always add up to all of it.

## Network use per program

The Network column shows what each program receives and sends together. Windows counts it for its own energy report, and TMN reads that count, without admin rights or a driver. The column stays empty for programs TMN may not read, such as services and programs with admin rights, and is left out where Windows doesn't offer the count. Traffic inside the PC isn't counted.

## Slowing a program down

"Slow down" keeps a program open but gives it at most a quarter of the processor's threads (rounded, at least one), and only when other programs don't need them. It also goes last at the disk, and Windows 11 may run it at a lower clock speed. It frees no memory and doesn't limit the graphics card. No admin rights are needed, except for programs that have them themselves.

"Full speed" puts back exactly what the program had before. TMN keeps that in `%APPDATA%\TMN\slowed.txt`, because a program stays slow when TMN is closed. With "Every time it runs" on, TMN slows the program down again whenever it starts, as long as TMN is running. A program that a slowed one opens, such as a game from its launcher, gets full speed within a second, or within a few while TMN is minimized or closed to the tray. PCs with more than 64 processor threads get everything except the thread limit.
