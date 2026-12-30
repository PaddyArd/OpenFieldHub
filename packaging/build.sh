#!/usr/bin/env bash
# Builds the installers into dist/. Runs on Linux and needs the .NET 10 SDK, makensis and dpkg-deb.
#   packaging/build.sh            both
#   packaging/build.sh windows    the Windows installer and zip
#   packaging/build.sh linux      the .deb files and .tar.gz
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
what=${1:-all}
name=openfieldhub
# The name up to 2.x. Its packages are replaced, and its command goes on working.
old=device-file-repository
mkdir -p dist
publish() { dotnet publish src/DeviceRepo.Desktop -c Release -r "$1" --self-contained -p:DebugType=none -p:SatelliteResourceLanguages=en -o "$2" --nologo -v quiet; rm -f "$2"/*.pdb "$2"/Microsoft.DiaSymReader*.dll; }

if [[ $what == all || $what == windows ]]; then
  work=$(mktemp -d)
  publish win-x64 "$work/OpenFieldHub"
  (cd "$work" && zip -qr "$OLDPWD/dist/$name-$version-windows-x64-portable.zip" OpenFieldHub)
  # The setup offers the readers as a part of their own. What it installs also works as the Modify button of Windows.
  mv "$work/OpenFieldHub/readers" "$work/readers"
  makensis -V2 -DVERSION="$version" -DMODIFY -DREADERS="$work/readers" -DOUTPUT="$work/OpenFieldHub/Modify.exe" packaging/windows.nsi
  # The uninstaller removes exactly the files that were installed, in case the person chose a folder with other files in it.
  (cd "$work/OpenFieldHub" && { find . -type f -printf '%P\n'; } | sed 's:/:\\:g; s:.*:Delete "$INSTDIR\\&":' ; cd "$work/OpenFieldHub" && find . -mindepth 1 -depth -type d -printf '%P\n' | sed 's:/:\\:g; s:.*:RMDir "$INSTDIR\\&":') > "$work/files.nsh"
  makensis -V2 -DVERSION="$version" -DSOURCE="$work/OpenFieldHub" -DREADERS="$work/readers" -DOUTPUT="$PWD/dist/$name-$version-windows-x64-setup.exe" packaging/windows.nsi
  rm -r "$work"
fi

if [[ $what == all || $what == linux ]]; then
  work=$(mktemp -d)
  publish linux-x64 "$work/$name"
  chmod -R u=rwX,go=rX "$work/$name"
  tar -C "$work" --owner=0 --group=0 -czf "dist/$name-$version-linux-x64.tar.gz" "$name"
  root=$work/deb
  mkdir -p "$root/opt" "$root/usr/bin" "$root/usr/share/applications" "$root/usr/share/icons/hicolor/256x256/apps" "$root/DEBIAN"
  mv "$work/$name" "$root/opt/$name"
  ln -s "/opt/$name/OpenFieldHub" "$root/usr/bin/$name"
  ln -s "$name" "$root/usr/bin/$old"
  install -m 644 packaging/linux.desktop "$root/usr/share/applications/$name.desktop"
  install -m 644 src/DeviceRepo.Desktop/Assets/icon.png "$root/usr/share/icons/hicolor/256x256/apps/$name.png"
  cat > "$root/DEBIAN/control" <<CONTROL
Package: $name
Version: $version
Architecture: amd64
Maintainer: TheLooneyLab <noreply@localhost>
Installed-Size: $(du -sk "$root/opt" | cut -f1)
Depends: libc6, libstdc++6, libfontconfig1, libx11-6, libice6, libsm6
Recommends: ca-certificates, xdg-utils
Suggests: $name-readers
Conflicts: $old
Replaces: $old
Section: electronics
Priority: optional
Description: Library for industrial device description files
 Keeps GSD, GSDML, EDS, ESI, IODD and other device files with their revisions,
 works offline and syncs with a OpenFieldHub server.
CONTROL
  # The readers are a package of their own, so that a computer can do without them.
  extra=$work/readers-deb
  mkdir -p "$extra/opt/$name" "$extra/DEBIAN"
  mv "$root/opt/$name/readers" "$extra/opt/$name/readers"
  cat > "$extra/DEBIAN/control" <<CONTROL
Package: $name-readers
Version: $version
Architecture: amd64
Maintainer: TheLooneyLab <noreply@localhost>
Installed-Size: $(du -sk "$extra/opt" | cut -f1)
Depends: $name
Conflicts: $old-readers
Replaces: $old-readers
Section: electronics
Priority: optional
Description: Built-in document readers for OpenFieldHub
 Shows PDF, Markdown and text documents in the app. Without this package they
 open in the programs that the system uses.
CONTROL
  chmod -R u=rwX,go=rX "$root/opt" "$extra"; chmod -R go-w "$root"
  dpkg-deb --build --root-owner-group "$root" "dist/${name}_${version}_amd64.deb" >/dev/null
  dpkg-deb --build --root-owner-group "$extra" "dist/$name-readers_${version}_amd64.deb" >/dev/null
  rm -r "$work"
fi
ls -lh dist
