# Releasing and updating

1. Change the version by pushing a tag: `git tag v0.2.0` then `git push origin v0.2.0`.
2. GitHub Actions runs every test, builds the installer and uploads a **draft** release.
3. Add release notes on GitHub and publish it. Installed apps offer the update the next time they open.

The app checks at startup and from **Settings > Check for updates**. It never interrupts a mock, backs up saved work first, and keeps data outside the install folder. If an update fails, the old version still runs. The portable version can't update itself: download the new zip instead.

**Public or private:** the app reads releases from this repository without a login, so releases must be public. For a private repository, host the files behind your own login and set `updateFeedPath`. Never put a GitHub token in the app.

**Signing:** without a code-signing certificate, Windows SmartScreen warns people when they install. Once you have one, add its `signtool` arguments as a repository secret called `SIGN_PARAMS`.

**Testing an update on your PC:** build two versions into one folder with `build/pack.ps1`, install the first and set `REVISE_UPDATE_FEED` to that folder before opening the app.
