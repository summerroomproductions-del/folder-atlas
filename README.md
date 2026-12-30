# Folder Atlas

**Visual Disk Space Analyzer** for Windows.

![The map: every file is a block, and bigger blocks use more space](screenshots/1-map-dark.png)

Shows what is using space on a drive, finds duplicates, and keeps track of how folders grow.
It never changes, moves, uploads or downloads your files. The only things it can delete are its own snapshots and schedules.

**Run:** download `Folder.Atlas.exe` from the Releases page, or build it yourself (see below). Then open it, choose a folder or drive, press Scan.

| Tab | What it does |
| --- | --- |
| Map | The folder's contents as a map, bars or a pie. Double-click to go in, Backspace to go up, right-click for File Explorer. |
| Reports | Largest, oldest, newest and temporary files; largest folders; totals by type, size, age, repeated name, attribute, owner and depth. |
| Search | Finds files and folders by name, size, age, attribute and owner. Use `;` between patterns, such as `*.mp4; *.mov`. |
| Duplicates | Finds files with identical contents. |
| Snapshots | Saves a scan to open later, shows a folder's size over time, and lists what changed between two dates. |
| Schedule | Has Windows run scans at set times, saving and emailing reports. Works while the app is closed, as long as you're signed in. |
| Network | Lists shared folders on the network. Double-click one to scan it. |

Reports, Search and Duplicates cover the folder open on the Map tab. Click a column heading to sort.
**Export** saves any list as Excel, PDF, a web page, CSV or text.

Good to know:

- OneDrive files that are online only take no space here, so they are not counted and are never downloaded.
- Folders Windows keeps private can't be read, so a drive total can be lower than Windows reports.
- Sizes are file sizes. Files that Windows compresses or stores under two names can make a total higher than Windows reports.
- Long lists show the first 1,000 files (10,000 for Search, 5,000 for changes), and exports hold the same rows. The line above each list says so.
- A snapshot of a whole drive can take tens of MB. A schedule clears its own oldest ones past the number you choose.
- Trends cover folders up to three levels below the one scanned.
- If you move `Folder Atlas.exe`, open each schedule and save it again, because Windows runs it from the old place.
- Email needs a server that accepts port 587 with encryption. Windows encrypts the saved password for your account.

Files it keeps: settings, email details and schedules in `%APPDATA%\Folder Atlas`; snapshots in `%LOCALAPPDATA%\Folder Atlas\Snapshots`.

## Screenshots

These show made-up sample files.

**Light mode**
![The map in light mode](screenshots/2-map-light.png)

**Pie chart**
![A folder's contents as a pie chart](screenshots/3-pie.png)

**Reports**
![The largest files report](screenshots/4-reports.png)

**Duplicates**
![Three sets of duplicate files](screenshots/5-duplicates.png)

**Snapshots**
![A folder's size over ten weeks, and which folders grew](screenshots/6-snapshots.png)

**Schedule**
![A weekly scheduled report](screenshots/7-schedule.png)

## Build and license

**Build:** run `build.cmd`. It uses the C# compiler built into Windows, so there is nothing to install. `tests` holds the checks.

**License:** [MIT](LICENSE). Anyone can use, change and share it, as long as they keep the license notice.
