# Homebrew Cask for NetworkMonitor Desktop (macOS)
# Update `version` and `sha256` from dist/SHA256SUMS.txt on each GitHub Release.
cask "networkmonitor" do
  version "0.1.0"
  sha256 "REPLACE_WITH_SHA256_MACOS_UNIVERSAL_DMG"

  url "https://github.com/msolimanacc/NetworkMonitor/releases/download/v#{version}/NetworkMonitor-#{version}-macos-universal.dmg"
  name "NetworkMonitor"
  desc "Default-deny DNS firewall and traffic monitor desktop client"
  homepage "https://github.com/msolimanacc/NetworkMonitor"

  depends_on macos: ">= :monterey"

  app "NetworkMonitor.app"
  binary "#{appdir}/NetworkMonitor.app/Contents/MacOS/netmon-cli"
  binary "#{appdir}/NetworkMonitor.app/Contents/MacOS/netmon-daemon"

  zap trash: [
    "~/Library/Application Support/NetworkMonitor",
    "~/Library/Preferences/io.networkmonitor.desktop.plist",
    "~/Library/Logs/NetworkMonitor",
  ]

  caveats <<~EOS
    If macOS Gatekeeper blocks the unsigned/ad-hoc app on first launch:
      xattr -dr com.apple.quarantine "/Applications/NetworkMonitor.app"

    To enable system-wide DNS enforcement via pf:
      sudo "/Applications/NetworkMonitor.app/Contents/Resources/setup-pf-anchor.sh"
  EOS
end
