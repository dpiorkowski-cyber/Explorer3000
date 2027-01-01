<p align="center"><img src="Assets/icon-512.png" width="128" alt="Explorer3000"></p>

# Explorer3000

[Polski](README.pl.md) | **English**

A file explorer for Windows and Linux built around **workspaces**. Each workspace is a tab in the top bar with its own pane layout, e.g. “Downloads | To upload | Backup” side by side. One click switches the whole set of folders. No tree on the left, no windows that open in a tab one time and in a new window the next.

On top of that: a favorites panel for files and scripts, and built-in folder sync (mirror, two-way, merge, update) with a schedule – a simple replacement for FreeFileSync that can import its jobs.

![Explorer3000: photo thumbnails, a file list and an archive opened as a folder](docs/images/screenshot.png)

## Features

- **Workspaces in a tab bar.** Each workspace remembers where you were in every pane, also after you close the app. The ⌂ button takes a pane back to its home folder.
- **12 layout templates** (1 pane, 2/3/4/6 columns, 2 rows, 2x2, 3x2, 2x3, 3x3, 1 large + 2, 2 + 1 large), picked from thumbnails or with Ctrl+Shift+← / →. Drag pane borders with the mouse. When you switch to a smaller layout, the panes set aside come back with their folders once the layout grows again.
- **Sidebar:** collapsible sections This PC (with drives, including USB sticks as soon as they are plugged in), the user folder (AppData, Downloads, Desktop, Documents, Pictures, Music, Videos), **Cloud** (OneDrive, Google Drive, iCloud, Proton Drive), **Network** (mapped drives and `\\server\share` shares, “+” maps a drive), **Hosts** and **Pinned**. A click opens the folder in the active pane. You can drop files straight onto sidebar folders. Pin a folder with a right-click or by dragging it onto “Pinned”; reorder by dragging. Pinned folders, favorites and sync jobs can be arranged into **groups and subgroups** (drag and drop, “Move to group ▸”, collapse / expand all).
- **Hosts:** saved servers with several connection methods: files over **SFTP, FTPS, FTP and WebDAV** (Nextcloud, Synology, Hetzner Storage Box; browse like a normal folder, copy both ways with progress and cancel, edit files and send them back), **SSH terminal** (Windows Terminal / the desktop terminal), **RDP** remote desktop, **VNC**, a **web** page and your own programs (e.g. PuTTY, WinSCP, Remmina). Import from `~/.ssh/config`, PuTTY and Remmina. **SFTP signs in like ssh and Dolphin**: the default “Automatic” login reads `~/.ssh/config` (a typed alias such as `my-server` fills in the address, port, user and key), uses keys from the **SSH agent** (`SSH_AUTH_SOCK`, e.g. systemd's `ssh-agent.socket` or KWallet; passphrase-protected keys without asking), then keys from `~/.ssh`, and finally the account password. You can also pick “SSH agent” only, “Key from file” (passphrase asked when connecting, stored only on request in the system keyring) or “Password”. The server key is checked against `~/.ssh/known_hosts` (the same file the terminal uses): an unknown key must be confirmed by its SHA256 fingerprint and is then added to `known_hosts`; a changed key shows a warning with the old and new fingerprints and needs explicit consent. The FTPS certificate is confirmed on first connection. **SSH keys** window: new ed25519 key, import, install a key on many servers at once. Passwords are kept only in Windows Credential Manager / the keyring (Secret Service), or optionally in a host database encrypted with a **master password** (with lock on idle, export and encrypted backups). A connection set to the wrong protocol for its port (e.g. FTPS on an SFTP port) is recognized before any password is sent, with a “Switch to SFTP and connect” fix; “Detect” in the connection method window sets the protocol for you. FTPS servers that require TLS session reuse on data connections (e.g. FileZilla Server) work too: the program switches to GnuTLS for them automatically. The status bar shows which account you are logged in as, and server panes refresh by themselves (every 30 s while the window is active, and after every sync).
- **Sharing folders on the local network** (right-click a folder → “Share on the network…”, the **Shared** section of the sidebar): **FTPS** for computers (FileZilla, WinSCP, Explorer3000, the Linux file manager), **SMB** as a system share (Windows: `New-SmbShare` with the administrator prompt, sign-in with a Windows account or a **separate account for shares** created in one click, with a lockout indicator and “Unlock”; Linux: Samba `net usershare` without root, as in Nemo, with a sign-in wizard and a custom login name instead of the account name) and an **HTTPS page for phones and TVs** with a **QR code** (scanning it signs the phone in without typing the password; videos with seeking, photos, folder as zip, file upload, sorting by name, date and size; on a TV a single-use **6-digit code** valid for 10 minutes instead of the password). The same HTTPS share can be mounted as a **WebDAV network drive** (`davs://` on Linux, “Map network drive” on Windows after trusting this computer's certificate). An **upload-only** folder (“drop box”): others drop files in but cannot see the contents. **One-time links** to a file or folder (right-click → “Share link…”): valid for 1 hour, 24 hours or 7 days, one download or unlimited, with a QR code. Safe by default: local network only, encrypted connections only (this computer's certificate with a fingerprint to compare), read-only by default, a guest never writes, a random password in the password store, an address is blocked after 5 wrong passwords, connection log. FTPS and HTTPS work while the program runs (optionally started with it); SMB shares until stopped. Firewall: a rule for private networks in the Windows installer, a ready `ufw` or `firewall-cmd` command on Linux.
- **Archives as folders:** zip, 7z, rar, tar, tar.gz, tar.xz and tar.bz2 open in the pane like a folder (with 7-Zip also iso, cab, wim and others), including password-protected ones and archives inside archives. Read-only: copying and dragging from an archive extracts the files. “Compress…” to zip, tar.gz or (with 7-Zip) 7z on all CPU cores, with a choice of compression level and a password (AES-256, through 7-Zip), and “Extract to folder”. Compressing and extracting run in the operations window, just like copying, and videos and photos go into the archive without pointless recompression. Shortcuts to other files (symbolic links) can be added with one checkbox.
- **Thumbnail view** (button in the pane header, remembered per folder): a grid with photos, PDFs and videos, size 64-256 px with a slider or Ctrl+wheel. On servers, image thumbnails on request per folder.
- **Favorite files** (star at the right edge of the top bar, Ctrl+Shift+B): a collapsible panel on the right with scripts and documents opened with one click. Add a file with a right-click (Add to favorites), Ctrl+D or by dragging it onto the panel. By default it is just a link to the original. With “Keep a copy” the app keeps a copy in `Ulubione` in the config folder, refreshes it when the file changes and opens it when the original is gone (a “copy” badge). Scripts (`.bat`, `.cmd`, `.ps1`, and on Linux executable files with `#!`) run in a console window that stays open; programs run without it. This can be changed per file.
- **Folder sync** (the lower, collapsible part of the favorites panel, separated by a movable bar): a simplified FreeFileSync. A job is one or more folder pairs and a mode: **mirror** (the right folder becomes a copy of the left one), **two-way** (changes and deletions from both sides; if a file changed on both sides, the newer one wins), **merge** (missing files both ways, the newer one wins, nothing is deleted) or **update** (only new and newer files, nothing is deleted). Either side of a pair can be a **folder on a server** (SFTP, FTPS, FTP from Hosts), in every mode: files deleted or overwritten on the server go to `.explorer3000-kosz/<date>/` in the pair's folder there (cleaned after 30 days), so nothing on the server is deleted for good. Folders are picked in Explorer3000's own folder window (the same sidebar, servers, search, new folder), and ⇄ swaps the left and right folder. Clicking a job opens it for editing, ▶ shows a preview (how much will be copied, overwritten and deleted) and syncs with progress. Reorder by dragging. Deleted and overwritten files go to the Recycle Bin (on Windows, when the drive's Recycle Bin is turned off or a file is larger than its limit, it is gone for good: the preview says how many files that is). Exclusions and an **include** filter (e.g. only `*.jpg`) use FreeFileSync syntax. Instead of the Recycle Bin you can turn on **versioning**: deleted and overwritten files go to a versions folder with the date in the name (by default `.explorer3000-wersje` in the pair's folder, cleaned up after a chosen number of days; in a chosen folder each job gets its own subfolder). Right-click a folder → **Add to sync** creates a backup to a default target (you set two such targets under “More” in the section header). “+” → **Import from FreeFileSync** brings over existing jobs (`.ffs_gui`, `.ffs_batch`). An optional **schedule** with any number of times (daily, weekly, every X hours / minutes, at logon) adds the job to Windows Task Scheduler (folder `\Explorer3000\`) or to user systemd timers / autostart on Linux; a time missed while the computer was off runs once after it starts. The job then runs without a window (`Explorer3000 --sync <id>`) and reports errors with a notification; a server pair uses the saved password, and without one it is paused with an explanation. Scheduled jobs always start the installed program (a newer test version takes them over while it is newer). Safeguards: a pair is skipped when the source folder does not exist or one side is suddenly empty (e.g. a disconnected drive). If the empty side is intended, the preview window has a “Sync anyway” button; the schedule always skips such a pair. A folder with excluded content is never deleted as a whole. When the system trash refuses (e.g. a drive without write access to its root), deleted and overwritten files go to `.explorer3000-kosz/<date>/` in the pair's folder (cleaned after 30 days). On FAT/exFAT USB sticks a time difference of exactly one hour (DST, another time zone) does not count as a change. The **Sync dashboard** (under “More”) shows scheduled jobs, the last result and the next run, with “Sync selected”.
- **Sync preview, progress and history:** the preview is a list like in a file explorer, with a plain-language summary, a filter (copy, update, delete, conflicts) and sorting. Progress shows data and items separately, with speed graphs, time remaining and “From:” / “To:” paths. Large files are copied bypassing the system cache, so a copy to a slow USB drive runs steadily and does not slow the computer down. The sync window does not block the program. When it finishes, “Show report” gives a summary, and the full report with the event log opens as Markdown. “More” in the section header opens the **sync history**: all runs (also scheduled ones) with status, time, number of files and size, with sorting and links to the summary and the report, filters by period (today, 7 days, 30 days) and result (successful, failed), and pages of 100 rows.
- **Backups:** the sync job window has a **Job** list: folder sync or a backup kind – a **restic repository** (Windows and Linux), **btrfs snapshots (snapper)** and a **libvirt virtual machine** (Linux). Backups use the same schedule, history, report and **commands before and after** (a program with arguments and a time limit; a failing “before” holds the run, “after” gets the result in `E3K_RESULT`; pass passwords through a file or an environment variable, not in the arguments). Old backups are kept 7 daily / 4 weekly / 6 monthly. restic: the repository password is kept in the system password store and passed through an environment variable, a missing repository is created, “Restore from restic…” in the job menu. btrfs: the newest snapper snapshot is sent to the backup drive (`btrfs send` / `receive`, incremental), and a folder job can **read its source from a btrfs snapshot** (a consistent copy of a single moment). Snapshot operations go through a small **root helper** with a polkit action that is installed deliberately: `sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder>` (review the script first; it only works on the places in `/etc/explorer3000/root-helper.conf`). libvirt: only a shut-off machine is backed up (XML, file disks with holes kept, NVRAM). A pair folder can also be an **rclone remote** (`rclone:name:path`, ☁ next to the field) without mounting; **sensitive** jobs go to the cloud only through a `crypt` remote. **Jobs report** in the Sync dashboard: every job with its settings and last result (`zadania.md`).
- **Help** (⚙ → Help - how to use…): the most important features and keyboard shortcuts.
- **This PC:** a drive view with free space and a usage bar. “Parent folder” from `C:\` leads here.
- **Details list:** folders on top, newest files first by default. Clicking a column header changes the sort order and remembers it for that folder in all panes. The default sort order for other folders is set with the ⇅ button in the top bar.
- **Drag and drop between panes:** within one drive or one server it moves (**Ctrl = copy**, **Ctrl+Shift = create a shortcut**); onto another drive, network share or server it copies (**Shift = move**), as in Windows File Explorer. A label next to the cursor says “Move to: …” / “Copy to: …”. Dropping onto a folder in the list puts the files in that folder. Works with File Explorer and other programs too.
- **Name conflicts in one window** for the whole operation: Replace / Skip / Keep both / **Replace older only**. When you drag a folder onto an existing folder, the contents are merged.
- **Copy and move progress window** like in sync: data and items with speed, time remaining, the “From / To” file and “Cancel” (a cancelled file is not left truncated; a file being replaced stays untouched). When it appears (from X MB or N files, always, never) and whether it closes by itself: ⚙ → Program settings → Windows and menus → Copy progress window.
- **Undo and redo (Ctrl+Z / Ctrl+Y):** move, copy, delete and rename, up to 20 operations back. Every operation shows an “Undo” toast. On Windows, Ctrl+Z also restores deleted files from the Recycle Bin. Cut files (Ctrl+X) are greyed out until pasted.
- **Batch rename** (F2 on several selected files): a pattern with numbering, find / replace, preview before renaming. When the new name is taken by another file (the browser saved “pc (1).txt” because “pc.txt” was already there), the Notes column shows which one is older and offers **“replace the older file”**: the older one goes to the Recycle Bin / Trash and the newer one keeps the clean name (Ctrl+Z undoes all of it). Renaming a single file asks the same.
- **Preview pane** (Alt+P): image, text, folder contents, thumbnail and file information.
- **Folder comparison** (⇄ in the top bar or two selected folders): size and date, contents on request, with filters.
- **Disk usage analysis** (chart icon in the top bar, or right-click → Analyze disk usage…): a tree from the largest, largest files and types, multi-threaded scanning; skips links, other file systems and cloud folders. **Report for an AI chat** (“Report for an AI chat…” in the analysis window): text to paste into Claude or another language model - folder tree, largest and long-unused files, recognized node_modules, caches, temporary files and backups, optionally duplicates; with a preview, a length limit and name anonymization, never sent anywhere. **Duplicates** (right-click → Find duplicates…): files with identical content (SHA-256) in groups with the space to reclaim; selected copies go to the Recycle Bin (one copy of every group always stays). **Folder sizes** in the list: View → Folder sizes.
- **View** (eye in the top bar): hidden files (Ctrl+H), file name extensions, preview pane. Next to it the **Always on top** button.
- **Open and save dialogs of other programs:** on Windows a bar with the sidebar folders, pinned folders and folders open in Explorer3000 appears next to the system “Open / Save” dialog – a click takes the dialog to that folder. On Linux Explorer3000 can replace the file chooser (XDG portal: Chrome, Vivaldi, Firefox, Flatpak) or add the same bar to GTK and Qt dialogs (X11).
- **First-run wizard:** language, theme, open and save dialogs, default file explorer, running in the background, updates and the progress window in one place (later: ⚙ → First-run wizard).
- **Language:** English or Polish, by default the system language (⚙ → Program settings → Appearance → Język / Language or in the first-run wizard; takes effect after a restart).
- **Deleting:** Delete sends to the Recycle Bin without asking, with an “Undo” bar (on Windows Ctrl+Z works for 60 s). Shift+Delete deletes permanently after confirmation. On drives without a Recycle Bin (network drives, USB sticks) the app always asks.
- **Customizable context menu:** our actions, selected items from the native Windows menu (7-Zip, VS Code, “Open with”…), custom actions (any program with `{path}`, `{paths}`, `{dir}`… parameters) and an “Analyst actions” submenu. The rest of the Windows menu is always under “All Windows options ▸”, and the app suggests moving frequently used items up. A menu editor with import and export (⚙ → Program settings → Edit context menu or “Customize this menu…”).
- **Analyst view** (Ctrl+Shift+A): SHA-256/SHA-1/MD5, digital signature (also catalog signatures of system files), Mark-of-the-Web with zone and domain, ADS, company, version, **original name with mismatches highlighted**, entropy, attributes, creation date. Choose columns with a right-click on the header. Computed in the background only for visible files, at low priority and without any internet queries.
- **Search** (Ctrl+F or just start typing): a filter in the folder, search in subfolders, **in file contents** (results with the line number and a snippet), and with [Everything](https://www.voidtools.com) running, instant search across the whole computer.
- **Total Commander-style shortcuts** (option in ⚙ → Program settings → Keyboard, off by default): F3 preview, F4 edit, F5 / F6 copy / move to the other pane, Shift+F6 rename, F7 new folder, F8 delete; refresh then becomes Ctrl+R.
- **Recommended programs** (⚙): Everything, 7-Zip, Notepad++, Sysinternals, HxD, PowerToys, Obsidian, VS Code – detected and installed with winget.
- **Default file explorer** (⚙ or a checkbox in the installer): folders from the desktop and other programs, and Win+E, open in Explorer3000 in a temporary “Opened” tab that leaves your workspaces alone. The “Restore Windows File Explorer” shortcut in the Start menu works even if the app would not start, and uninstalling restores File Explorer automatically. **Show in folder** from Chrome, Edge, Firefox or Vivaldi then opens the folder in Explorer3000 with the downloaded file selected (on Linux too, through `org.freedesktop.FileManager1`).
- **No permission:** a folder you cannot open shows “You don't have permission to open this folder.” instead of an empty list.
- **Color themes** (⚙ → Program settings): the default one and seven more, each dark, light or same as the system. “Change colors…” replaces any of the 46 colors and saves your own theme, with export and import to a file. Colors can also come from a `style.css` file, e.g. written by matugen or pywal. You can set your own picture as the window background, one for the whole window or repeated as tiles. The Linux version looks the same as the Windows one (the same Fluent icons and colors).
- **File operations** (Ctrl+J): one window with a queue, pause, and finishing after the program closes or crashes; Ctrl+Z works after a restart too. On Linux, clones on btrfs and XFS, sparse files and attributes travel with the file, “Do it as administrator” and “Safely remove”. SHA256SUMS checksum lists to check that nothing changed.
- **Tidying an old drive** (right-click a folder): a report with proposals (already elsewhere, junk, old videos, large and old files, what is only here), decisions with preview, a plan before anything happens and quarantine instead of permanent deletion. **Earlier versions** of a file from restic backups, sync and (Linux) btrfs snapshots. On Linux **backups of Podman apps** and disk images opened like folders.
- **Command palette** (Ctrl+K), your own shortcuts, select by pattern, **quick look** with Space (Markdown, coloured code), `type:` `size:` `date:` filters, search inside documents and saved searches, **column view**, **git** branch and file states. On Linux, tags and comments as in Dolphin.
- **Shared settings** on several computers through an encrypted file in a folder (cloud, share) and a **TV view** (large tiles, slideshow, arrow keys only).

## Shortcuts

| Shortcut | Action |
|---|---|
| Enter / double-click | Open |
| Backspace, Alt+↑ | Up |
| Alt+←, mouse back button | Back |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / cut / paste (compatible with File Explorer) |
| Ctrl+Shift+C | Copy path as text |
| Ctrl+M, Ctrl+Shift+M | Create a shortcut next to the file / paste a shortcut to the copied files |
| Delete / Shift+Delete | To Recycle Bin / permanently |
| Ctrl+Z | Undo the last operation (move, copy, delete, rename) |
| Ctrl+Y, Ctrl+Shift+Z | Redo an undone operation |
| F2 | Rename (on several selected files: batch rename) |
| Ctrl+H | Show / hide hidden files |
| Alt+P | Preview pane |
| Ctrl+Shift+N | New folder |
| F5 | Refresh (with Total Commander shortcuts: Ctrl+R) |
| Ctrl+wheel, Ctrl +/- | Thumbnail size |
| Ctrl+1…9, Ctrl+Tab | Switch workspace |
| Ctrl+Shift+← / → | Previous / next pane layout |
| Ctrl+B | Show / hide the sidebar |
| Ctrl+Shift+B | Show / hide favorite files |
| Ctrl+D | Add selected files to favorites |
| Ctrl+F or start typing | Search (Esc closes) |
| Ctrl+Shift+A | Analyst view |
| Ctrl+K or Ctrl+Shift+P | Command palette |
| Space | Quick look |
| Ctrl+J | File operations |
| Ctrl+S, Ctrl+Shift+I | Select by pattern, invert selection |
| F9 | Calculate checksums and signature for the selection (also large files) |
| Shift+right-click | Menu with extended Windows options |

Workspace tabs: **double-click** renames, **right-click** opens options (edit layout and home folders, duplicate, delete), **drag** reorders. Hold a dragged file over a tab and the workspace switches.

## Installation

Download `Explorer3000-Setup-<version>.exe` from [Releases](https://github.com/dpiorkowski-cyber/Explorer3000/releases) and run it. Nothing else to install and no administrator rights needed. There is also a portable version (zip) that runs without installation.

The installer is not signed with a certificate, so Windows SmartScreen may show “Windows protected your PC”. Click **More info → Run anyway**.

Settings and workspaces stay after uninstalling, so after reinstalling everything is in place.

### Updates

Once a day, at startup, Explorer3000 checks the latest release. When there is a newer version, it shows a bar with **Install**, **When I close**, **What's new**, **Skip this version** and **Later**. **Install** downloads the installer, checks its SHA-256 against GitHub's data, installs it silently and starts the new version. **When I close** downloads the update right away and installs it only after you close the program (no interruption; not when you log out). The portable version only opens the release page.

The first time a newer version starts, the program shows **What's new** - the notes of that release in its language (also in ⚙ → Updates → **What's new in this version…**).

Manual check and turning off the automatic one: ⚙ → **Updates**. There you also find **Get test version…** (`vX.Y.Z-experimental.N` releases; later test versions then arrive by themselves) and **Return to official release…** (with a copy of the configuration before downgrading).

Test versions are in a private repository. The program therefore asks for its address and a read-only GitHub token, keeps the token in the system password store (Windows Credential Manager, KWallet, GNOME Keyring) and sends it only to `api.github.com`. Without access to that repository there is nothing to set up here: official releases are public and arrive without signing in.

**Reporting a bug:** ⚙ → “Report a bug…” prepares a report with your description, the program and system version and the latest errors, and opens it in your browser on GitHub. File, user and server names and addresses are replaced with numbers, and you see the whole text before you submit it. Errors are recorded in `bledy.log` in the configuration folder, without passwords or tokens.

## Linux

The Linux version (Avalonia) has the same workspaces, 12 layouts, sidebar with pinned folders and hosts, favorite files panel, folder sync (scheduled with user systemd timers, or `crontab` without systemd; optionally also after logout), drag and drop with Ctrl = copy, name conflicts, Trash with undo, preview, comparison, disk usage analysis and the analyst view. Differences from Windows:

- **Trash** follows the freedesktop standard (the same one Dolphin, Nautilus and Nemo use): files from other drives go to the trash on that drive, and files deleted in another file manager show up in Explorer3000. **“Trash” in the sidebar** lists all trash folders with the original location and deletion date: Restore (as “file (2)” when the name is taken), Delete permanently (Delete), Empty Trash; files dropped on Trash go to the Trash. Typing `trash:/` in the address bar opens it too.
- **Open with** (right-click): programs for the file type with the default one on top, and "Other program…" with search and "Always open files of this type with this program" (saved in `~/.config/mimeapps.list`, the same file Dolphin, Nautilus and `xdg-open` read). The default program for a type can also be set without opening the file: “Choose the default program for .md files…” in that submenu or “Opens with: … [Change…]” in Properties (as in Windows). The opened program's window comes to the front, also when the program was already running (KDE Plasma). When the system has no program for a file, this window appears instead of nothing. On desktops without their own opener (Hyprland, Sway, i3) the program picks the application itself following the same specification as KDE and GNOME, so `.md` goes to the Markdown program, not to the text editor.
- **File origin** instead of Mark-of-the-Web: the `user.xdg.origin.url` / `user.xdg.referrer.url` attributes written by Chrome and Firefox. Right-click → Analyst actions → Extended attributes shows all xattrs.
- **Search across the whole computer** with `plocate` (instead of Everything), when installed.
- **Default file manager** (⚙) sets `inode/directory` with `xdg-mime` and remembers the previous one (e.g. `nemo.desktop`). Restore it from ⚙, from the “Restore the previous file manager” action on the menu icon or with `explorer3000 --przywroc-menedzer`.
- **Super+E** (⚙, KDE Plasma, Cinnamon and GNOME) opens Explorer3000. It is turned on together with the default file manager. Dolphin (KDE) or the “Home folder” shortcut (Cinnamon, GNOME) gives up Super+E and gets it back when you turn it off.
- **USB drives:** when you plug in a drive, a notification with a “Mount and open” button appears (turn it off in ⚙ → Program settings). An encrypted drive (LUKS) with its key in `/etc/crypttab` opens without asking for a password; without a key you type the password in a terminal.
- **Run in background** (⚙): starts with the desktop (`~/.config/autostart`), tray icon, closing the window hides it, and “Exit” in the icon menu closes the program. In GNOME the icon needs the AppIndicator extension.
- **Updates** (⚙ → Updates): the `.deb` version downloads the new package, checks SHA-256 and installs it with `pkexec apt`. The tar.gz version downloads the new archive, checks SHA-256 and replaces the program folder in place (no password if the folder is writable; a folder owned by root, e.g. `/opt` unpacked with sudo, is replaced the same way after the password in `pkexec`). The pacman package (`explorer3000-bin`, from the PKGBUILD in Releases) downloads the tar.gz archive, checks SHA-256, builds the package locally with `makepkg` (needs `base-devel`) and installs it with `pkexec pacman -U`. The RPM version downloads the `.rpm` file, checks SHA-256 and installs it with `pkexec dnf install` (Fedora, RHEL and derivatives) or `pkexec zypper install` (openSUSE). Every installation type gets test versions and the return to the official release the same way.
- **Cloud in the sidebar:** drives mounted with rclone (Google Drive, Proton Drive, iCloud Drive, OneDrive…) and accounts from “Online Accounts” (gvfs) appear in the Cloud section. How to connect them, step by step: [docs/linux-cloud.en.md](docs/linux-cloud.en.md) (the same in the program: Cloud → “How to connect cloud storage…”).
- **Network:** SMB shares via gvfs (“+” → Connect to server, e.g. `smb://nas/data`).
- **Open and save dialogs** (⚙ → Program settings → Windows and menus → Open and save dialogs): Explorer3000 as the file chooser via `xdg-desktop-portal` (programs using the XDG portal) and a folder bar next to other programs' GTK / Qt dialogs (X11).
- **Properties** of files and folders with permissions (owner / group / others, octal notation).
- **Open as administrator** (folder menu, or the button under “You don't have permission…”): a new window running as root via `pkexec`, as in Nemo, marked with a red bar.
- Custom actions can run in a terminal or with `pkexec` (as root).
- **File clipboard shared with other programs:** Ctrl+C / Ctrl+X / Ctrl+V works both ways with Nemo, Nautilus, Caja, Thunar and Dolphin (`x-special/gnome-copied-files` and `text/uri-list` formats). Terminals and editors get paths as text.
- **Drag and drop between programs** (X11): drag files from Explorer3000 to Nemo, a browser (e.g. as an attachment) or an editor, and from Nemo to Explorer3000.
- **Recommended programs** (⚙): plocate, 7-Zip, attr, ExifTool, GHex, Meld, VS Code, Obsidian – detected and installed from the distribution repository (apt, pacman, dnf or zypper via `pkexec`) or from Flathub.
- No native system context menu yet (Nemo, Nautilus and Dolphin each have their own actions).

### Installing on Linux

All files are in [Releases](https://github.com/dpiorkowski-cyber/Explorer3000/releases) (64-bit x86). The commands below download the latest full release by themselves and work in bash, zsh and fish. After installing, Explorer3000 is in the application menu, and `explorer3000` starts it from a terminal. The program then installs updates itself (⚙ → Updates), the same way it was installed.

**Linux Mint, Ubuntu, Debian, Pop!_OS, Zorin, elementary** (`.deb` package):

```bash
curl -L -o /tmp/explorer3000.deb "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*_amd64\.deb' | head -1)"
sudo apt install /tmp/explorer3000.deb
```

You can also download `explorer3000_<version>_amd64.deb` and install it with a double-click.

**Fedora, RHEL, AlmaLinux, Rocky Linux** (`.rpm` package):

```bash
curl -L -o /tmp/explorer3000.rpm "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*\.x86_64\.rpm' | head -1)"
sudo dnf install /tmp/explorer3000.rpm
```

**openSUSE Tumbleweed and Leap** (the same `.rpm`; the package is not signed, hence `--allow-unsigned-rpm`):

```bash
curl -L -o /tmp/explorer3000.rpm "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*\.x86_64\.rpm' | head -1)"
sudo zypper install --allow-unsigned-rpm /tmp/explorer3000.rpm
```

**Arch, CachyOS, EndeavourOS, Manjaro** (the `explorer3000-bin` package built from the release's PKGBUILD; it is not in the AUR yet):

```bash
sudo pacman -S --needed base-devel
mkdir -p /tmp/explorer3000 && cd /tmp/explorer3000
curl -L "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*explorer3000-bin-aur-[^"]*\.tar\.gz' | head -1)" | tar -xz
cd aur && makepkg -si
```

`makepkg` downloads the program and checks its SHA-256 sum, and `-si` installs the package with its dependencies.

**Other distributions** (the `.tar.gz` archive, no root needed, into `~/.local`):

```bash
mkdir -p ~/.local/opt ~/.local/bin ~/.local/share/applications
curl -L "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*linux-x64\.tar\.gz' | head -1)" | tar -xz -C ~/.local/opt
ln -sf ~/.local/opt/explorer3000/explorer3000 ~/.local/bin/explorer3000
sed -e "s|/opt/explorer3000/explorer3000|$HOME/.local/opt/explorer3000/explorer3000|" -e "s|^Icon=.*|Icon=$HOME/.local/opt/explorer3000/explorer3000.png|" ~/.local/opt/explorer3000/explorer3000.desktop > ~/.local/share/applications/explorer3000.desktop
```

The archive needs these system libraries: ICU, OpenSSL 3, fontconfig with any font (e.g. DejaVu), libX11, libICE, libSM and libsecret. Most desktops already have them.

**Test versions** (`-experimental`) are not the "latest release" on GitHub, so the commands above do not download them. They are in a private repository; with access to it, switch to them from the program: ⚙ → Updates → **Get test version…**.

**Uninstalling:** `sudo apt remove explorer3000` (Debian / Ubuntu / Mint), `sudo dnf remove explorer3000` (Fedora / RHEL), `sudo zypper remove explorer3000` (openSUSE), `sudo pacman -R explorer3000-bin` (Arch), and for the archive: `rm -r ~/.local/opt/explorer3000 ~/.local/bin/explorer3000 ~/.local/share/applications/explorer3000.desktop`. Settings stay in `~/.config/Explorer3000`.

Configuration: `~/.config/Explorer3000/config.json`. `explorer3000 --diag` prints the paths and drives the app sees.

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
src/Explorer3000.Core/     shared core: models, configuration, file operations, analysis, translations
src/Explorer3000.Windows/  WPF app (Windows 10/11)
src/Explorer3000.Linux/    Avalonia app (Linux)
packaging/                 .deb, .rpm, tar.gz and PKGBUILD scripts
tools/I18n/                translation tool (wraps strings, checks dictionaries)
```

```powershell
dotnet run --project src/Explorer3000.Windows      # Windows
```

```bash
dotnet run --project src/Explorer3000.Linux        # Linux
packaging/linux/build-linux.sh 1.4.0               # .deb + tar.gz + PKGBUILD into dist/
```

Local installer (also requires [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
.\build-installer.ps1 -Version 1.4.0
```

The output goes to `dist\`.

### Translations

User-facing text is written in Polish in the code and wrapped in `L.T("…")`; English lives in `src/Explorer3000.Core/Localization/en/*.json` (key = the Polish text). Rules and glossary: [GLOSSARY.md](src/Explorer3000.Core/Localization/GLOSSARY.md). `dotnet run --project tools/I18n/I18n.csproj -- check` lists missing translations and unwrapped strings.

## Releasing

Push a version tag:

```powershell
git tag v1.4.0
git push origin v1.4.0
```

GitHub Actions builds the installer and the portable version for Windows plus .deb, .rpm, tar.gz and PKGBUILD for Linux and publishes them in Releases. Publishing to the AUR and Fedora COPR is prepared but not turned on yet ([docs/packaging.md](docs/packaging.md)). The **Build** workflow checks the packages with every release and can be started by hand.

## Configuration

`%APPDATA%\Explorer3000\config.json` is readable JSON with workspaces, layouts and folders – easy to back up or move to another computer. Open the folder from the ⚙ menu. The `Sync` subfolder holds the two-way sync state, the last run result and the log of every job (`<id>.md`, Markdown, newest run on top). The history of all runs is in `Sync/history.jsonl`, full reports in `Sync/Reports` (newest 300).

A full `.e3kbak` backup (the “Host database” window → export, also the automatic backups) contains the whole program: hosts with passwords, SSH keys, `config.json` and share passwords. The sharing certificate is in the `udostepnianie` subfolder (`certyfikat.pfx`, password in the password store); if you delete it, the program creates a new one with a new fingerprint.

## Stack

C# / .NET 10. Windows: WPF + [WPF-UI](https://github.com/lepoco/wpfui) (MIT). Linux: [Avalonia](https://avaloniaui.net) 12 (MIT).

## License

MIT, see [LICENSE](LICENSE).
