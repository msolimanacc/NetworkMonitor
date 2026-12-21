%define _build_id_links none
%define debug_package %{nil}
%global __os_install_post %{nil}

Name:           networkmonitor-desktop
Version:        %{ver}
Release:        1
Summary:        NetworkMonitor DNS lock desktop client, daemon, and CLI
License:        PolyForm-Noncommercial-1.0.0
URL:            https://github.com/msolimanacc/NetworkMonitor
BuildArch:      %{target_arch}
AutoReqProv:    no

Requires:       gtk3
Requires:       libxkbcommon
Requires:       mesa-libGL
Requires:       dbus-libs
Requires:       nftables
Requires:       ca-certificates
Recommends:     libayatana-appindicator-gtk3
Conflicts:      networkmonitor-cli

%description
NetworkMonitor Desktop connects to a self-hosted NetworkMonitor server to
monitor DNS activity in real time, approve or deny domains, manage rules and
service presets, and display local netmon-daemon DNS lock status.

Includes netmon-ui, netmon-daemon, and netmon-cli.

%prep
# Prebuilt binaries supplied via %{bindir}

%build
# Prebuilt binaries supplied via %{bindir}

%install
rm -rf %{buildroot}
mkdir -p %{buildroot}/usr/bin
mkdir -p %{buildroot}/usr/lib/systemd/system
mkdir -p %{buildroot}/usr/share/applications
mkdir -p %{buildroot}/usr/share/metainfo
mkdir -p %{buildroot}/usr/share/icons/hicolor/scalable/apps
mkdir -p %{buildroot}/etc/netmon

install -m 0755 %{bindir}/netmon-ui %{buildroot}/usr/bin/netmon-ui
install -m 0755 %{bindir}/netmon-daemon %{buildroot}/usr/bin/netmon-daemon
install -m 0755 %{bindir}/netmon-cli %{buildroot}/usr/bin/netmon-cli
install -m 0644 %{linuxdir}/netmon-daemon.service %{buildroot}/usr/lib/systemd/system/netmon-daemon.service
install -m 0644 %{linuxdir}/networkmonitor.desktop %{buildroot}/usr/share/applications/networkmonitor.desktop
install -m 0644 %{linuxdir}/io.networkmonitor.Desktop.metainfo.xml %{buildroot}/usr/share/metainfo/io.networkmonitor.Desktop.metainfo.xml
install -m 0644 %{assetsdir}/networkmonitor.svg %{buildroot}/usr/share/icons/hicolor/scalable/apps/networkmonitor.svg

for sz in 16 32 48 64 128 256 512; do
  mkdir -p %{buildroot}/usr/share/icons/hicolor/${sz}x${sz}/apps
  install -m 0644 %{assetsdir}/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png \
    %{buildroot}/usr/share/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png
done

%post
mkdir -p /etc/netmon
chmod 0700 /etc/netmon || true
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi

%preun
if [ "$1" -eq 0 ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl stop netmon-daemon.service >/dev/null 2>&1 || true
  systemctl disable netmon-daemon.service >/dev/null 2>&1 || true
fi

%postun
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi

%files
%attr(0755,root,root) /usr/bin/netmon-ui
%attr(0755,root,root) /usr/bin/netmon-daemon
%attr(0755,root,root) /usr/bin/netmon-cli
%attr(0644,root,root) /usr/lib/systemd/system/netmon-daemon.service
%attr(0644,root,root) /usr/share/applications/networkmonitor.desktop
%attr(0644,root,root) /usr/share/metainfo/io.networkmonitor.Desktop.metainfo.xml
%attr(0644,root,root) /usr/share/icons/hicolor/scalable/apps/networkmonitor.svg
%attr(0644,root,root) /usr/share/icons/hicolor/*/apps/networkmonitor.png
%dir %attr(0700,root,root) /etc/netmon
