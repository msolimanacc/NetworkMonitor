%define _build_id_links none
%define debug_package %{nil}
%global __os_install_post %{nil}

Name:           networkmonitor-cli
Version:        %{ver}
Release:        1
Summary:        NetworkMonitor headless server CLI and DNS lock daemon
License:        PolyForm-Noncommercial-1.0.0
URL:            https://github.com/msolimanacc/NetworkMonitor
BuildArch:      %{target_arch}
AutoReqProv:    no

Requires:       ca-certificates
Recommends:     nftables
Conflicts:      networkmonitor-desktop

%description
Lightweight headless NetworkMonitor agent for Linux servers, VMs, and
containers with zero GUI dependencies. Provides netmon-cli and netmon-daemon
with systemd integration.

%prep
# Prebuilt binaries supplied via %{bindir}

%build
# Prebuilt binaries supplied via %{bindir}

%install
rm -rf %{buildroot}
mkdir -p %{buildroot}/usr/bin
mkdir -p %{buildroot}/usr/lib/systemd/system
mkdir -p %{buildroot}/etc/netmon

install -m 0755 %{bindir}/netmon-cli %{buildroot}/usr/bin/netmon-cli
install -m 0755 %{bindir}/netmon-daemon %{buildroot}/usr/bin/netmon-daemon
install -m 0644 %{linuxdir}/netmon-daemon.service %{buildroot}/usr/lib/systemd/system/netmon-daemon.service

%post
mkdir -p /etc/netmon
chmod 0700 /etc/netmon || true
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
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

%files
%attr(0755,root,root) /usr/bin/netmon-cli
%attr(0755,root,root) /usr/bin/netmon-daemon
%attr(0644,root,root) /usr/lib/systemd/system/netmon-daemon.service
%dir %attr(0700,root,root) /etc/netmon
