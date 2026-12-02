# Flatpak packaging

Ascolotl for Flathub, as `io.github.sonatique.Ascolotl`. The other builds don't use these files.

| File | What it is |
|---|---|
| `io.github.sonatique.Ascolotl.yml` | The flatpak-builder manifest: builds the release tag from source, offline |
| `nuget-sources.json` | The app's NuGet packages, for the offline build |
| `io.github.sonatique.Ascolotl.metainfo.xml` | AppStream data: the Flathub page |
| `io.github.sonatique.Ascolotl.desktop` | The applications-menu entry, as `tools/package/pack.cs` writes it |
| `io.github.sonatique.Ascolotl.mime.xml` | The AsciiDoc file type (`text/x-asciidoc`, `*.adoc`), which Linux lacks |

The build is `publish.ps1`'s Linux publish (self-contained, single file, trimmed, ReadyToRun) for
linux-x64 and linux-arm64, except that the native libraries stay beside the executable: the
tarball extracts them into `~/.net` at every start.

## Regenerate nuget-sources.json

After a package change, on Linux, from a clean checkout of the release tag:

```sh
flatpak install flathub org.freedesktop.Sdk//26.08 org.freedesktop.Sdk.Extension.dotnet10//26.08
git clone https://github.com/flatpak/flatpak-builder-tools ../flatpak-builder-tools
python3 ../flatpak-builder-tools/dotnet/flatpak-dotnet-generator.py \
  packaging/flatpak/nuget-sources.json src/Ascolotl.App/Ascolotl.App.csproj \
  --freedesktop 26.08 --dotnet 10 --dotnet-args -p:Configuration=Release
```

It lists only the app's packages, the same for both architectures. The runtime pack, the
ReadyToRun compiler and the trimmer come from the SDK extension's own feed
(`/usr/lib/sdk/dotnet10/nuget/packages`), at the version its SDK asks for, so an SDK update
needs no new list. Leave out `--runtime`: it only adds those packs, and with two runtimes the
script's parallel restores came out incomplete. The script also ignores a failed restore: check
its output for errors.

For a new release, also set `tag` and `commit` in the manifest and add a `<release>` to the
metainfo.

## Build and test locally

With Flathub's own tools ([org.flatpak.Builder](https://docs.flathub.org/docs/for-app-authors/submission#before-submission)),
in this folder:

```sh
flatpak install flathub org.flatpak.Builder
flatpak run org.flatpak.Builder --force-clean --sandbox --user --install --install-deps-from=flathub \
  --mirror-screenshots-url=https://dl.flathub.org/media/ --compose-url-policy=full \
  --repo=repo builddir io.github.sonatique.Ascolotl.yml
flatpak run io.github.sonatique.Ascolotl

flatpak run --command=flatpak-builder-lint org.flatpak.Builder manifest io.github.sonatique.Ascolotl.yml
flatpak run --command=flatpak-builder-lint org.flatpak.Builder repo repo
flatpak run --command=appstreamcli org.flatpak.Builder validate io.github.sonatique.Ascolotl.metainfo.xml
```

`builddir`, `repo` and `.flatpak-builder` are build output. The two screenshot options make the
build's AppStream data point at Flathub's mirror, as Flathub's build does; without them the
`builddir` and `repo` lints report `appstream-external-screenshot-url`.

In a Docker container (`--privileged`, any distro's `flatpak`): run `mount --make-rshared /`
first, or the build fails at "Finishing app" with `Command 'Ascolotl' not found`, and run
flatpak under `dbus-run-session` with `XDG_RUNTIME_DIR` set to an existing folder before
`dbus-run-session` starts, or the export fails with `... is not a valid icon: Format not
recognized`. Work outside `/root`: the generator's sandbox can't see it, and it then writes an
empty list.

## Sandbox

The manifest comments give the reason for each permission: X11 (Avalonia has no Wayland
backend), OpenGL, the home folder, and the network for Kroki. Portals need no permission: file
dialogs, opening web and mail links, and the light or dark preference.

What does not work in the sandbox:

- **Local diagram tools.** `dot`, `plantuml` and `mmdc` on the host's PATH are out of reach;
  Kroki works.
- **Documents outside the home folder** (other drives, `/mnt`, `/media`) open through the file
  dialog, but their includes, images and Git repository are out of reach, and pasted images can't
  be saved beside them.
- **Settings** live in `~/.var/app/io.github.sonatique.Ascolotl/config/Ascolotl`, not in
  `~/.config/Ascolotl`, so they are not shared with the tarball build. Extra spelling
  dictionaries go in the `dictionaries` folder there.

## Submit to Flathub

Only the owner of the `sonatique` GitHub account can do these:

1. Fork [flathub/flathub](https://github.com/flathub/flathub) with all branches, and branch off
   `new-pr`.
2. Add the manifest, `nuget-sources.json`, the metainfo, the desktop file and the MIME file at
   the top of that branch.
3. Open a pull request against `new-pr` titled `Add io.github.sonatique.Ascolotl`, and answer its
   checklist and the reviewers. A comment `bot, build` starts a test build.
4. After the merge, accept the invitation to `flathub/io.github.sonatique.Ascolotl` (GitHub
   two-factor authentication is required); releases are then pull requests there.
5. Sign in to flathub.org with that GitHub account and verify the app, which `io.github.sonatique`
   allows.

The license is `GPL-3.0-only`, as the owner confirmed. The metainfo's screenshots link the release
tag's copies, so change their URLs with each new `<release>`.
