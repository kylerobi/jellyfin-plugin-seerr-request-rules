# Working on this repository

Jellyfin plugin (C#, `Jellyfin.Plugin.SeerrRequestRules/`) that keeps show requests in Seerr to one season at a time. Targets **Jellyfin 12 / .NET 10 only**. See README.md.

## How it works

- `Worker` looks at Seerr every `CheckSeconds`: `GET request/count` is cheap, listing requests makes Seerr ask Sonarr and Radarr, so it lists only when something is waiting. One check runs at a time.
- `RequestRules` handles each pending show request: decline check first, then trim, then approve. The request is read again just before it is changed, because someone may have answered it meanwhile.
- Seerr facts (3.5.2): only **pending** requests can be changed, approved or declined (409 otherwise), hence `AutoApprove`, which takes `AUTO_APPROVE_TV` away. A PUT empties server, profile, root folder and tags unless they are sent along. Changing the permissions of user 1 or administrators is refused. A full limit is a 403 "Series Quota exceeded.". A retry changes `updatedAt`, so retries are counted from first sight.
- `StateStore` (`state.json`, mode 600) holds what was taken away and has to go back: permissions, new people's default, Jellyfin Enhanced's switch, the default limits from before. Everything is put back when the rules are off, in Preview, and in `OnUninstalling`. Never take something away without storing it first.
- `NextSeason` reacts to real playback stops only, counts episodes watched to the end, requests in the person's name (`X-API-User`), and never requests a season twice for one person.
- `OtherAutoRequest` turns off `AutoSeasonRequestEnabled` of Jellyfin Enhanced by reflection while `AutoRequest` is on. While that switch is on, a request also passes when only its threshold + 1 episodes are left, or its requests would be declined.
- `DeclineMail` (setting `EmailDeclined`) tells people why a season was declined, one email per person and round, after the round and in the background: it must never hold up or stop the rules. It goes through Email Hub's `HubApi` by reflection (`EmailHubBridge.cs`, the same file as in Password Reset and Account Requests). Addresses are read from those two plugins' files or Seerr when sending, and never stored or logged. `Status.email` is `ready`, `setup` or `missing`; the page offers to install Email Hub when it's missing.
- `SeerrSource` can take the address and key from another plugin's settings by reflection; the setting names must match.
- The default mode is Preview, on purpose: another tool may still be changing requests.
- The popup (`PopupDeclined`) uses the same text: `DeclineMail.Message` makes a `Notice`, which waits in the state until that person has seen it, or until the season is fine after all (`ForgetNotice`). `WebHooks` adds `Web/client.js`, which only watches for successful POSTs to a path with `/request` or `/requests`, never changes them, and then calls `POST Declined`; that runs a check at once (`Worker.RunSoonAsync`, at most one waiting). `DeclinedController` takes the person from the sign-in, never from a parameter.
- After a start, the worker waits 20 seconds before its first round: wait that long in tests.
- Seerr gives people it imported from Jellyfin their user name as email address, so check that it looks like one.
- Titles and names on the page are only set with `textContent`. Never put a dollar sign followed by a brace in `configPage.html`: Jellyfin removes it.

## Test builds before pull requests

The maintainer tests every change from the **KyleRobi Beta** catalog, not zip files: push the working branch, **don't open a PR yet**, ask the maintainer, push the same commit to `beta` (the workflow publishes `beta-<version>` and adds it to `manifest-beta.json`), give the version, the repo link and what to test, then open the PR once it's confirmed. Test builds are numbered `<latest release>.<100 + commit count>` (`0.1.0.<n>` before the first release).

## Testing

Run the real `jellyfin/jellyfin` and `seerr/seerr` images with a small stand-in for TMDB and Sonarr (python http.server), and a stub plugin with Jellyfin Enhanced's assembly name and settings. Check at least: off and preview change nothing; trimming keeps profile, folder and tags; declined and passed around the set point; administrators and exempt people; auto-approve taken and put back, also for new people and on uninstall; next season with a used-up limit, an unaired season and one already requested; Sonarr and Seerr down; hundreds of requests at once.

## Releases

- Versions below 1.0.0 are betas (KyleRobi Beta catalog). Releases happen after the PR is merged, from the latest `main`, with the **Publish release** button, only after asking the maintainer and getting a yes each time:
  `gh api -X POST repos/kylerobi/jellyfin-plugin-seerr-request-rules/actions/workflows/build.yml/dispatches -f ref=main -f 'inputs[release_version]=X.Y.Z' -f 'inputs[changelog]=What changed, for people updating'`
- Don't delete or recreate a release after the workflow ran; never edit `manifest.json` by hand except to remove a broken entry or reword a changelog. A release's version can't be reused.
- After any beta or release, refresh the catalog: `gh api -X POST repos/kylerobi/jellyfin-plugin-repo/actions/workflows/update-catalog.yml/dispatches -f ref=main`, and check the version is listed.
- Changelogs are for users, in plain words (`Changelog:` lines in commit messages; `Changelog: none` to skip).

## Tabs and Menus notice

The settings page starts with a notice that asks for the Tabs and Menus plugin (`needsTabsAndMenus`). Every plugin of the catalog has the same block; its source is `docs/needs-tabs-and-menus.html` in jellyfin-plugin-tabs-and-menus. Change it there first, then copy it.
