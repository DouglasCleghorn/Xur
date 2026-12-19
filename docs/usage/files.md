# Files

Open **Storage manager → Files**. Choose **Storage files** for a mounted disk
or **Workstation files** for a workstation home. To transfer models or training
data between drives and preserve profile paths, use
[Move files](storage.md#move-selected-items).

Click a folder to open it. Use **Up** to go back one level or a breadcrumb to
jump to any parent. The copy icon beside the breadcrumbs copies the full
directory path. Middle-click or Ctrl/Cmd-click a mount, folder, breadcrumb,
**Up**, file location tab or **Open folder** to open it in a new browser tab.

For a model or workspace item Xur recognizes, choose **Change drive** beside
its name or **Show in Move files** from its menu. This highlights the matching
entry in **Move files**, where you can check saved profiles and choose a drive.
Following the link leaves your selection unchanged. You must review and confirm
the transfer before it starts.

**Storage files** lists the largest items first. **Disk usage** measures
allocated space, including for sparse files. The total above the grid covers
the current folder. Each bar compares an item with the largest item in the
listing, and its color matches the filesystem on **Overview**. On narrow
screens the bars appear below the sizes. **Workstation files** shows file length.
Use Enter or Right in a folder's name cell to open it, and Left to go up.

Folder sizes appear as each scan finishes. The list updates and sorts in
place. Xur caches measurements for 30 minutes. Choose **Refresh folder size**
to measure one item again.

Click a file name or choose **Details** from any row's menu to see the full
path and size. In **Storage files**, Details also shows the filesystem,
capacity and free space. Mounts labeled **Shared** use the same filesystem.
Their directory usage can differ or overlap. Do not add these measurements
together. Open **Details** on a mount to see which other mounts share it.

Use the search box to search the grid’s columns together. Click a column heading
to sort, or its filter icon to filter that column. **Clear filters** appears
while a search or filter is active and resets both.
Listings are read afresh when you open or refresh a folder. Each response is
limited to 500 entries; when there are more, **Find name on server** searches the
folder’s names beyond that limit.

The **⋯** menu also offers these actions.

- **Copy path** copies that item’s full path.
- **Download** downloads a file directly; **Download ZIP** streams a folder as a
  compressed ZIP, including empty folders. Links and special files are omitted.
- **Download original ZIP** keeps an existing archive unchanged; **Download ZIP
  (compressed)** rewrites its entries with compression.
- **Download ZIP (uncompressed)** streams a ZIP using stored entries, preserving
  multiple files in one download without compression. An existing ZIP is read
  entry by entry and rewritten; nothing is extracted onto the appliance. Encrypted
  ZIPs can be downloaded in their original form only.
- **Rename / move…** opens the [destination picker](#move-or-rename).
- **Delete…** requires confirmation before permanently removing an item. Deleting
  a folder removes its contents. Read-only mounts do not offer write actions.
- **Refresh folder size** measures that folder again.

## Move or rename

Choose **⋯ → Rename / move…**. Open a folder to enter it, use **Up** to go
back one level, or select a parent in the breadcrumb trail. To jump to a
folder, select **Edit path** and paste the absolute path from **Copy directory
path**, then press Enter. You can also enter a path relative to the selected
drive, share or workstation home. The folder must already exist.

**Name** starts with the original name. Edit it to rename the item, or leave it
alone and choose **Move here**. Xur never overwrites an existing item.
Workstation files stay inside that user's home.

In **Storage files**, choose a different writable local drive or mounted SMB
share to transfer a file, folder or symbolic link. A move within one mount
uses a rename.

**Verify file contents** is off by default for each move. Turn it on to detect
content changes that a size check would miss. Xur calculates a SHA-256
checksum while copying each file, then reads the copy back and compares
checksums. This extra read can take time, especially on an SMB share. If a
checksum differs, Xur stops and keeps the originals.

With either setting, Xur checks file sizes, link targets and changes to the
source and destination. It flushes the destination before removing originals.
**Moving** shows one progress bar for the entire selection. With verification
on, each pass accounts for half of a file's progress. **Finishing** covers
final checks, publication and cleanup.

The transfer continues after the dialog closes. Return to **Files** to see
an active transfer. If cleanup is interrupted, check both locations before
retrying. A crash can leave a hidden partial copy.

Cross-drive moves stop if the selection contains a nested mount or special
file. SMB uses the share's permissions.
An ordinary move does not update saved profile paths. Use **Change drive** for
managed models and training data.

### Check a job from an API client

For cross-drive moves, set `verify` to `true` or `false` in the JSON body of
`POST /api/storage/files/move`. Files sends the checkbox setting. Older clients
that omit `verify` keep checksum verification enabled. The file job reports
the selected value in `verify`.

The manager sends progress to Files over its Blazor connection. An accepted
cross-drive move returns HTTP 202 and a `transfer.id`. Use
`GET /api/jobs?kind=file-move&id=<id>` to check that exact move. A missing
job returns an empty array. Check both locations if the agent restarted or
a newer move replaced the previous result.

`GET /api/jobs` lists the latest file move in agent memory and up to 30
recent container preparations. Both filters are optional. Each entry includes
`id`, `kind` (`file-move` or `container-prepare`), `stage` and `busy`.
For file moves, `progress` is a fraction from 0 to 1 when measurable.
Wait for `stage` to reach `Complete` before treating a move as successful.

### Symbolic links between drives

Xur moves each link without following it. Moving a link on its own leaves
the target in place. When you move a folder, Xur uses the paths in that folder to
decide which links need updating.

- **Inside the folder**, relative links stay relative. An absolute link to
  a file inside the folder becomes relative so it still works after a rename.
- **Outside the folder**, a relative link such as `../shared/model.pt` becomes
  an absolute path on Xur. Existing external absolute paths stay as written.
  The original location must remain available. Other SMB clients may not
  understand Xur paths or the share's link format.

Xur leaves missing targets and link chains unresolved. It creates and checks
the links before copying file contents. If the destination cannot store a
link, the move stops and names the affected link. The source stays in place.
Moves within the same mount retain the original link text.

If Files offers **Open network shares**, follow the link to the affected
connection. When it is safe to interrupt access, choose **Disconnect**, then
**Connect** to enable symbolic links. Return to Files and retry the move.
You can keep the saved connection and its credentials.

## Sizes and downloads

Only folder-size measurements are cached, for 30 minutes. Storage measures the
current folder and all listed child folders in the background, including rows
outside the viewport, with immediate child-folder sizes preloaded for navigation.
**Refresh** in Storage files reloads the listing and measures usage again; the
row menu refreshes one folder or mount. Workstation files measures visible folders.
No directory listing is retained in this cache. Moves and deletes invalidate
sizes. Hardlinks are counted once within each scan; independent scans of
overlapping paths can include the same data. A `≥` marks a partial measurement;
errors appear as unavailable. Size scans have time, entry and depth limits, with
at most two running at once. A limited listing sorts only its first 500 entries,
so it may omit larger items; the folder total still scans beyond those entries
within the scan limits. These are directory measurements, not exclusive physical
space accounting for shared extents, snapshots or filesystem metadata.

File contents are streamed through the agent and control server in bounded
buffers, including archive downloads. ZIP libraries retain archive entry metadata,
but do not hold the archive’s file contents in memory. Links and nested mounts are
not followed. A file that changes or becomes unreadable while downloading can
interrupt the download. A failed recursive delete can leave a partially deleted
folder; refresh its listing before retrying.
