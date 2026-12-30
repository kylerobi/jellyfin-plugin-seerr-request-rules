# Seerr Request Rules for Jellyfin

Keeps show requests in [Seerr](https://github.com/seerr-team/seerr) to one season at a time, so nobody fills the server with ten seasons of a show they stop watching after two episodes.

- **A request for a whole show becomes one for its first season.** You choose how many seasons may stay.
- **Later seasons wait until the earlier one is watched.** Someone who asks for season 2 while season 1, which they requested themselves, is mostly unwatched gets it declined. How much has to be watched is up to you (half by default). A popup in Jellyfin tells them what to watch first, and if you like, they get the same by email.
- **The next season can be requested by itself** as soon as someone reaches that point.
- **Requests that pass are approved**, for everyone or only for people who had auto-approve in Seerr. Or leave the approving to you.
- **Failed requests are sent again**, for example when Sonarr didn't answer.
- **Seerr's default request limits** can be changed from the same page.

It starts in **Preview**: nothing changes in Seerr, and the Activity tab lists what would have been done. Turn it on when you like what you see.

Movies are never touched. Targets **Jellyfin 12** (.NET 10).

## Settings

Dashboard → Seerr Request Rules.

![General tab](docs/screenshots/general.png)

### Season rules

![Season rules tab](docs/screenshots/season-rules.png)

A season counts as watched far enough when someone has watched the chosen share of its episodes, or is that far into it, even if they skipped some. If the earlier season isn't in the library yet, the later one is declined; if it was there and has been removed, the request passes. They can ask again once they've watched enough.

**Show people a popup when a season is declined** (on by default) tells them which season was declined, how much of the earlier one they have to watch first, and how far they are. When the next season is requested automatically, it says that this will be done on their behalf. It shows right after they request something in Jellyfin's web client, or an app that uses it, with a plugin such as Jellyfin Enhanced or Network Pages. For requests made elsewhere, such as in Seerr itself, it shows the next time they open Jellyfin, for up to 7 days. It never covers a video that is playing.

![The popup](docs/screenshots/popup.png)

**Email people when a season is declined** (off by default) says the same by email. If several of their requests are declined at once, they get one email. [Email Hub](https://github.com/kylerobi/jellyfin-plugin-email-hub) sends it, with its mail server and look; the settings page offers to install that plugin when it's missing. The address comes from Password Reset, Account Requests or Seerr, in that order. If Seerr itself also emails people about declined requests, turn that off there, or they get two.

### Next season

![Next season tab](docs/screenshots/next-season.png)

The next season is requested in that person's name, so their own permissions and request limit count. When the limit is used up, it is requested once there is room again. Marking episodes as played doesn't set it off, only watching does. A season that hasn't started yet is requested on its first day. One you remove or decline isn't requested again for that person.

### Request limits, people and shows

![Request limits tab](docs/screenshots/request-limits.png)

![People and shows tab](docs/screenshots/people-and-shows.png)

Individual people can be left alone, for the rules, the next season, or both. Shows can be left alone by title.

### Activity

![Activity tab](docs/screenshots/activity.png)

The screenshots use made-up titles and accounts.

## What it changes, and how it's put back

| Where | What | When it's put back |
| --- | --- | --- |
| Seerr: auto-approve for shows | Taken away from people who have it, because Seerr can't change a request that is already approved. Auto-approve for movies stays. Can be turned off. | When you turn the rules or this setting off, or uninstall the plugin |
| Seerr: default permissions for new people | The same permission, for the same reason | The same |
| Jellyfin Enhanced: automatic season requests | Turned off while this plugin requests next seasons, so a season isn't requested twice. Its automatic movie requests stay as they are. | When next seasons, or the rules, are turned off here, or you uninstall the plugin |
| Seerr: default request limits | Only when you change them on the Request limits tab | With **Put back** on that tab |

Administrators, and people who may manage requests, are always approved by Seerr itself, so the rules don't apply to them.

## Works with

| Plugin or app | Required? | Used for |
| --- | --- | --- |
| [Seerr](https://github.com/seerr-team/seerr) | **Required** | The requests themselves |
| [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) | Optional | Its automatic season requests are turned off while this plugin does that; can also supply Seerr's address and API key |
| [Email Hub](https://github.com/kylerobi/jellyfin-plugin-email-hub) | Optional | Sends the email about a declined season |
| [Seerr Quota](https://github.com/kylerobi/jellyfin-plugin-seerr-quota), [Account Requests](https://github.com/kylerobi/jellyfin-plugin-account-requests), [Password Reset](https://github.com/kylerobi/jellyfin-plugin-password-reset), [Email Hub](https://github.com/kylerobi/jellyfin-plugin-email-hub) | Optional | Can supply Seerr's address and API key |

If another tool already trims or approves requests, keep this plugin in Preview until that tool is gone. Two of them would work against each other.

## Install

1. In Jellyfin: Dashboard → Plugins → Repositories → add `https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-repo/main/manifest.json` under the name `KyleRobi` (beta builds: the `manifest-beta.json` catalog, name `KyleRobi Beta`).
2. Install **Seerr Request Rules** from the Catalog and restart Jellyfin.
3. Dashboard → Seerr Request Rules: under **Seerr details from**, pick a plugin that already has Seerr's address and API key, or choose **Type them below** and enter them. Press **Test connection**, then **Save**.
4. Look at the Activity tab for a while, then set **Rules** to **On**.

People are matched to Seerr by their Jellyfin account, so they have to be imported from Jellyfin or sign in to Seerr with Jellyfin.

**Tabs and Menus:** Seerr Request Rules is meant to run together with [Tabs and Menus](https://github.com/kylerobi/jellyfin-plugin-tabs-and-menus). If that plugin is missing, the settings page offers to install it; if you still have Custom Tabs, it offers to replace it and keeps your tabs and settings. Seerr Request Rules works without it too.

## Security

- Everything under `SeerrRequestRules/` is for administrators only, except the popup: its script is public, and signed-in people can read and clear only the messages about their own requests.
- What a popup says is kept with the person's Jellyfin id until they have seen it, or until 7 days have passed and another request is declined.
- Seerr's API key stays on the Jellyfin server. The settings file and the plugin's own file are readable only by the account Jellyfin runs as. If you type the key in yourself, an administrator's settings page can show it; if it comes from another plugin, only the server reads it.
- If Seerr's address redirects to another host or port, the key isn't sent on. The key is never written to the log.
- Seerr has only one kind of API key, and it gives full control of Seerr. Use an `https://` address if Jellyfin reaches Seerr over a network you don't trust.
- Email addresses are looked up when an email is sent, and never stored or logged by this plugin.
- The Activity list keeps the last 500 lines (show, person, what was done). **Clear list** empties it.

## Compatibility

Needs Jellyfin 12 and a Seerr server that Jellyfin can reach.

Tested with Jellyfin 12.4.0 and Seerr 3.5.2, with made-up shows and a stand-in for Sonarr: cutting, approving and declining, people with and without auto-approve, administrators, 240 requests at once, limits that are used up, Sonarr and Seerr being down, restarts, and uninstalling. The popup was tested with Jellyfin Enhanced 12.20, Network Pages 1.0.0 and requests made in Seerr itself. The emails were tested with Email Hub and a test mail server. The settings page was tested at desktop and phone widths.

Turning off Jellyfin Enhanced's season requests was tested with a stand-in that has the same settings, not with Jellyfin Enhanced itself. Jellyseerr was not tested.

## Build

`./build.sh` (needs Docker) or `dotnet publish Jellyfin.Plugin.SeerrRequestRules/Jellyfin.Plugin.SeerrRequestRules.csproj -c Release -o dist`.
