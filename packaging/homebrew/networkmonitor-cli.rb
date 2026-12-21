# Homebrew Formula for NetworkMonitor Headless CLI & DNS Lock Daemon
# Update `version` and `sha256` from dist/SHA256SUMS.txt on each GitHub Release.
class NetworkmonitorCli < Formula
  desc "Headless CLI and DNS lock daemon for NetworkMonitor"
  homepage "https://github.com/msolimanacc/NetworkMonitor"
  version "0.1.0"
  license "PolyForm-Noncommercial-1.0.0"

  on_macos do
    url "https://github.com/msolimanacc/NetworkMonitor/releases/download/v#{version}/networkmonitor-cli-#{version}-macos-universal.tar.gz"
    sha256 "REPLACE_WITH_SHA256_MACOS_UNIVERSAL_CLI_TARBALL"
  end

  on_linux do
    on_intel do
      url "https://github.com/msolimanacc/NetworkMonitor/releases/download/v#{version}/networkmonitor-cli-#{version}-linux-x86_64-musl.tar.gz"
      sha256 "REPLACE_WITH_SHA256_LINUX_X86_64_MUSL_CLI_TARBALL"
    end
  end

  def install
    bin.install "netmon-cli"
    bin.install "netmon-daemon"
    pkgshare.install "setup-pf-anchor.sh" if File.exist?("setup-pf-anchor.sh")
    pkgshare.install "com.networkmonitor.daemon.plist" if File.exist?("com.networkmonitor.daemon.plist")
  end

  service do
    run [opt_bin/"netmon-daemon", "--config-dir", "/etc/netmon", "--socket", "/var/run/netmon/daemon.sock"]
    keep_alive crashed: true
    require_root true
    log_path var/"log/netmon-daemon.log"
    error_log_path var/"log/netmon-daemon.err.log"
  end

  def caveats
    <<~EOS
      To enroll this host and enforce DNS lock on macOS:
        sudo #{pkgshare}/setup-pf-anchor.sh
        sudo netmon-cli up --server https://<SERVER> --setup-key-file <KEYFILE>
        sudo brew services start networkmonitor-cli

      To roll back firewall rules and remove saved credentials:
        sudo netmon-cli down
    EOS
  end

  test do
    assert_match version.to_s, shell_output("#{bin}/netmon-cli --version")
    assert_match version.to_s, shell_output("#{bin}/netmon-daemon --version")
  end
end
