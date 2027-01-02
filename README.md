# AndyScape

[![Test](https://github.com/aherrick/AndyScape/actions/workflows/test.yml/badge.svg?branch=main)](https://github.com/aherrick/AndyScape/actions/workflows/test.yml)

A Windows 11 app that puts a new photo on your desktop every so often: nebulas, mountains, coasts, skylines or your own pictures. It lives in the system tray, tells you what you're looking at and who made it, and needs no account or key.

![AndyScape's window and its tray panel, on a desktop with the photo that both of them show](assets/andyscape.jpg)

## Install

1. Get the installer from the [latest release](https://github.com/aherrick/AndyScape/releases/latest): `win-x64` for most PCs, `win-arm64` for ARM ones. Everything is in it, so there's no .NET to install first. Windows may warn that it isn't signed: choose **More info**, then **Run anyway**.
2. AndyScape starts right away: the first photo goes on your desktop and lock screen, and a new one follows every 30 minutes. It also starts with Windows from then on. If you don't want that, or your lock screen to change, switch it off in the window.
3. Pick your photo mix, add folders of your own photos and choose how often to change: from every 15 minutes to daily. If bright photos bother you, set **Only dark photos** to **At night** or **Always**.

Closing the window doesn't end AndyScape: it stays in the tray until you choose **Exit AndyScape**. Click its icon for the photo's story, **Next photo** and **Pause**, or double-click it for the window. Right-click it for a menu that also has **Photo sources**, **Photo history**, **Don’t show this photo again**, **Start with Windows**, **Check for updates** and **Exit AndyScape**, and says which version you have. Windows 11 keeps new icons behind the **^** arrow on the taskbar: drag it out of there to have it in sight.

When there's a new version, AndyScape tells you once a day until you say yes or no. It's only installed if you click that notification, or choose **Update** in the menu or at the top of the window, and say yes.

## Photo sources

**Photo sources**, in the window and in the tray menu, shows where the photos in each category come from: how every source is set up, how many photos it has and when it was last asked. Switch off what you don't like, or choose **Check now** to try them all. To see what each source sent and why some photos weren't used, choose **Open log** at the end of the page.

![The sources of the Space category, each with its number of photos and the time it was last asked](assets/sources.png)

| Built in | What it's used for |
| --- | --- |
| [Wikimedia Commons](https://commons.wikimedia.org/wiki/Commons:Featured_pictures) | Its featured pictures, in every category but Space, and its [quality images](https://commons.wikimedia.org/wiki/Commons:Quality_images) of islands, tropical beaches and auroras |
| [NASA](https://images.nasa.gov) | Space, and Earth from above |
| [ESA/Hubble](https://esahubble.org/images/), [ESA/Webb](https://esawebb.org/images/), [ESO](https://www.eso.org/public/images/) and [NOIRLab](https://noirlab.edu/public/images/) | Each observatory's Top 100, for Space and Night sky. For Night sky, there are also ESO's photos of Chile and of its survey telescopes, and NOIRLab's Image of the Week |
| [Library of Congress](https://www.loc.gov/collections/carol-m-highsmith/) | Carol M. Highsmith's photographs of America: mountains, water, cities, nature and Hawaii |
| [WordPress Photo Directory](https://wordpress.org/photos/) | Mountains, water, and tropical beaches and islands, shared by volunteers |

Built-in sources skip pictures of people, diagrams and signs as well as their descriptions allow. Only landscape photos of at least 1920 × 1080 are used, and the sharpest copy up to 3840 pixels wide.

### Add your own

Open a category and choose **Add source**. For photos that fit none of the built-in categories, choose **Add category** at the end of the page instead: give it a name and a first source, and it joins your photo mix with the same share as the others.

| Type | What to enter |
| --- | --- |
| RSS or Atom feed | The feed's own address, such as `https://example.com/feed`. Many sites link to theirs as "RSS" |
| Wikimedia Commons category | Its name or address, such as `Featured pictures of castles` |
| NASA search | What to look for on [images.nasa.gov](https://images.nasa.gov) |
| Library of Congress search | What to look for in Carol M. Highsmith's photographs |
| WordPress photo search | What to look for in the [WordPress Photo Directory](https://wordpress.org/photos/) |

AndyScape tries a source out before adding it, and says so if it can't use it. That happens with addresses that aren't a feed's, with sites that need an account or turn apps away, and with feeds whose photos are too small. What you add isn't filtered, so expect whatever that source has.

## Good to know

- AndyScape goes easy on the sites it uses: on its own, it fetches a source's list of photos only when it's that source's turn, and once a day at most. Before its first turn, a source says **Not needed yet**.
- Missed a good one? **History**, beside **Pause**, has the last 100 photos that were on your desktop. **Set as wallpaper** brings one back, until the next change.
- Two photos are always ready, so the next changes work offline. After that, the last photos come again, each in turn, until the connection is back.
- **Only dark photos** is set to **Never** at first, so any photo can come at any time. With **At night**, only dark ones come from 7 PM to 7 AM, and any by day, with a new photo at both times. **Always** is for a PC that should stay dark by day too, such as one on a TV. AndyScape goes by how bright a photo is, mostly from a small preview, and not by Windows' own dark mode. It remembers that, so each photo is measured only once. Where few are dark, such as tropical beaches, the same ones come more often. Without internet, the last dark ones come again. If there are none, a dark photo stays, and a bright one makes way for one that comes with AndyScape, of city lights under a starry sky. It tries again a few minutes later.
- After sleep, the photo changes once at most, however many changes were missed.
- When you change the background in Windows yourself, AndyScape pauses and keeps your choice until you resume.
- Every display gets the same photo, and so does every virtual desktop once you switch to it. How it fits is up to **Windows background settings**.
- The lock screen shows the same photo as your desktop, in place of Windows spotlight or whatever was there. If you don't want that, switch off **Same photo on the lock screen**. And when you choose something else for it in Windows, AndyScape keeps your choice and leaves the lock screen alone from then on.
- A photo you hid with **Don’t show this photo again** never comes back by itself. To undo that, open its category in **Photo sources**, where the photos you hid from it are listed, and choose **Show again**. Your own photos are at the end of the page.
- **My photos** takes JPEG, PNG and an iPhone's HEIC photos. HEIC needs Microsoft's HEVC Video Extensions, and some PCs come without them. There, the folder says how many photos it skips.

## Your data

Everything is in `%LOCALAPPDATA%\AndyScape`: the settings, the last ten photos or so and ten more dark ones if you want those, small copies of the last hundred, which ones you've seen lately, how bright each one is and a small log. AndyScape contacts only the photo sources, and GitHub to look for a new version: a minute after it starts, then once a day. It has no telemetry. Your own photos are only read, never changed or sent anywhere.

That folder stays when you update or uninstall the app. To remove everything, choose another background in Windows, uninstall the app and delete the folder.

## Build and release

This part is for changing AndyScape, not for using it. You need the .NET 11 SDK (`winget install Microsoft.DotNet.SDK.11`).

```powershell
dotnet run --project src/AndyScape                 # with the same settings as an installed copy, so exit that first
dotnet run --project src/AndyScape -- --dry-run    # with settings of its own, and without touching your desktop
dotnet test --project tests/AndyScape.Tests        # offline, with made-up photos
```

The built-in sources are in [ShippedSources.cs](src/AndyScape/Providers/ShippedSources.cs), one line each.

To release, push to `main`, then run the **Release** workflow in the Actions tab. It publishes the installers to a GitHub release, where installed copies find their update.

Licensed under the [MIT License](LICENSE). The photos belong to their creators, who are named beside each one. The one above is from NASA, ESA, CSA and STScI, and [the dark one that comes with the app](https://images.nasa.gov/details/iss062e103874) is from NASA.
