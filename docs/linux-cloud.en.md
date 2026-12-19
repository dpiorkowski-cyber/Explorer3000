# Cloud on Linux

Google, Proton and Apple do not release apps for their drives on Linux. You can still connect them so that they look like a regular folder. Explorer3000 detects such drives by itself and shows them in the sidebar on the left, in the **Cloud** section.

There are two ways:

- **Online Accounts**: the simplest, only for Google Drive (OneDrive too in newer GNOME). You click, sign in in your browser, done.
- **rclone**: a free program that connects almost any cloud: Google Drive, Proton Drive, iCloud Drive, OneDrive, Dropbox and many more. You need to type a few commands in a terminal once.

Type the commands from this guide in a **terminal** (in Mint: menu → Terminal, or Ctrl+Alt+T). Copy the text from the boxes and paste it into the terminal with **Ctrl+Shift+V**, then press Enter. When the terminal asks for a password, type the password of your account on this computer. No characters appear while you type - that is expected.

## Way 1: Google Drive through Online Accounts

**Ubuntu and other systems with GNOME:** Settings → Online Accounts → Google. Sign in and leave **Files** turned on.

**Linux Mint:** install the “Online Accounts” app:

```bash
sudo apt install gnome-online-accounts-gtk
```

Then start it from the menu (Online Accounts), add your Google account and leave **Files** turned on.

The drive is mounted the first time you open it. Open it once in the system file manager (it appears on the left as your Gmail address). From then on Explorer3000 shows it in the Cloud section as “Google Drive (you@gmail.com)”.

This way is convenient, but it can be slow with a large number of files. For syncing large folders rclone is better.

## Way 2: rclone (Google Drive, Proton Drive, iCloud Drive and others)

### Step 1. Installation

On Arch / CachyOS / Manjaro the repository rclone is current:

```bash
sudo pacman -S rclone fuse3
```

On Debian / Ubuntu / Mint the rclone in the system repository is often old, and Proton Drive and iCloud Drive work only in newer versions. It is best to install it from the rclone website, with one command:

```bash
sudo apt install curl fuse3
sudo -v ; curl https://rclone.org/install.sh | sudo bash
```

Check the version. iCloud Drive needs at least 1.69:

```bash
rclone version
```

### Step 2. Adding an account

Start the wizard:

```bash
rclone config
```

The wizard asks its questions one by one. Answer with a letter or a name and press Enter:

- `n`: new remote.
- **name**: a short name without spaces, e.g. `gdrive`, `proton` or `icloud`. You will need it in a moment.
- **Storage**: the type of cloud. Type `drive` for Google Drive, `protondrive` for Proton Drive, `iclouddrive` for iCloud Drive or `onedrive` for OneDrive.
- For the other questions, Enter (the default value) is usually enough.
- **Google Drive and OneDrive**: the wizard opens your browser. Sign in and allow access.
- **Proton Drive**: enter your Proton email and password. With two-factor authentication the wizard asks for the code.
- **iCloud Drive**: enter your Apple ID and password, then the code from your iPhone. According to the rclone documentation, “Advanced Data Protection” must be turned off and “Access iCloud Data on the Web” must be turned on in your Apple account.
- At the end, `y` (save), then `q` (quit).

### Step 3. Mounting as a folder

**Easiest from Explorer3000:** every connection from `rclone config` appears by itself in the **Cloud** section of the sidebar (greyed out when not connected). A click mounts it at `~/Chmura/<name>` and opens it; right-click a connected one → **Disconnect**. Folders synced with `rclone bisync` appear under the connection as “<folder> (bisync)”. Encrypted rclone configuration: start Explorer3000 with `RCLONE_PASSWORD_COMMAND` set (e.g. in `~/.config/environment.d/`); the program never asks for that password.

Manually, in a terminal: create an empty folder and mount the cloud into it. Example for Google Drive named `gdrive`:

```bash
mkdir -p ~/Cloud/GoogleDrive
rclone mount gdrive: ~/Cloud/GoogleDrive --vfs-cache-mode full --daemon
```

The same for Proton Drive:

```bash
mkdir -p ~/Cloud/Proton
rclone mount proton: ~/Cloud/Proton --vfs-cache-mode full --daemon
```

After a moment Explorer3000 shows the new drive in the **Cloud** section. The `--vfs-cache-mode full` option lets you open and save files normally (with a cache on the disk). `--daemon` runs rclone in the background, so you can close the terminal.

Unmounting:

```bash
fusermount3 -u ~/Cloud/GoogleDrive
```

### Step 4. Mounting when the computer starts

After you restart the computer, the drive has to be mounted again. To make this happen automatically:

- **Linux Mint:** menu → Startup Applications → “+” → Custom command.
- **Ubuntu (GNOME):** the “Startup Applications” app → “Add”. If you do not have it: `sudo apt install gnome-startup-applications`.

As the command, enter the same one as in step 3, but with the full path instead of `~` (replace `john` with your user name):

```bash
rclone mount gdrive: /home/john/Cloud/GoogleDrive --vfs-cache-mode full --daemon
```

## Syncing with the cloud

A cloud drive works in Explorer3000 like a regular folder: you can pin it and use it in a sync job (right-click the folder → Add to sync). The first sync of a large folder takes a long time, because every file goes over the internet.

## When something does not work

- **The drive is not in the Cloud section:** check that it is mounted. The command `mount | grep rclone` should print something.
- **“Transport endpoint is not connected”:** rclone has stopped working. Unmount the folder (`fusermount3 -u …`) and mount it again.
- **The `fusermount3` command is missing:** install it with `sudo apt install fuse3`.
- **The sign-in has expired:** `rclone config reconnect gdrive:` (with the name of your remote).
- Full rclone documentation: `https://rclone.org/docs/`
