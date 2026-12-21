#!/usr/bin/env bash
set -euo pipefail

# Safely register (or check/remove) the NetworkMonitor pf anchor in /etc/pf.conf.
#
# Usage:
#   sudo ./setup-pf-anchor.sh           # Install anchor lines and reload pf
#   sudo ./setup-pf-anchor.sh --check   # Check whether anchor is registered
#   sudo ./setup-pf-anchor.sh --remove  # Remove anchor lines and flush rules

PF_CONF="${PF_CONF:-/etc/pf.conf}"
ANCHOR_NAME="com.networkmonitor"
ANCHOR_PATH="/etc/pf.anchors/${ANCHOR_NAME}"
ANCHOR_LINE="anchor \"${ANCHOR_NAME}\""
LOAD_LINE="load anchor \"${ANCHOR_NAME}\" from \"${ANCHOR_PATH}\""
MODE="${1:-install}"

is_registered() {
  [[ -f "${PF_CONF}" ]] \
    && grep -Eq "^[[:space:]]*anchor[[:space:]]+\"${ANCHOR_NAME}\"" "${PF_CONF}" \
    && grep -Eq "^[[:space:]]*load[[:space:]]+anchor[[:space:]]+\"${ANCHOR_NAME}\"[[:space:]]+from[[:space:]]+\"${ANCHOR_PATH}\"" "${PF_CONF}"
}

case "${MODE}" in
  --check)
    if is_registered; then
      echo "pf anchor '${ANCHOR_NAME}' is registered in ${PF_CONF}."
      exit 0
    else
      echo "pf anchor '${ANCHOR_NAME}' is NOT registered in ${PF_CONF}."
      exit 1
    fi
    ;;

  --remove)
    if [[ "$(id -u)" -ne 0 ]]; then
      echo "Error: must run as root to modify ${PF_CONF}" >&2
      exit 1
    fi
    if [[ -f "${PF_CONF}" ]]; then
      BACKUP="${PF_CONF}.netmon-backup.$(date +%Y%m%d%H%M%S)"
      cp -p "${PF_CONF}" "${BACKUP}"
      TMP_CONF="$(mktemp)"
      trap 'rm -f "${TMP_CONF}"' EXIT
      grep -Ev "(# Managed by NetworkMonitor|anchor \"${ANCHOR_NAME}\"|load anchor \"${ANCHOR_NAME}\" from \"${ANCHOR_PATH}\")" "${PF_CONF}" > "${TMP_CONF}" || true
      if /sbin/pfctl -nf "${TMP_CONF}" >/dev/null 2>&1; then
        mv "${TMP_CONF}" "${PF_CONF}"
        chmod 0644 "${PF_CONF}"
      else
        echo "Error: resulting ${PF_CONF} failed syntax check; keeping original (${BACKUP})." >&2
        exit 1
      fi
    fi
    if command -v pfctl >/dev/null 2>&1; then
      /sbin/pfctl -a "${ANCHOR_NAME}" -F all >/dev/null 2>&1 || true
      if [[ -f "${PF_CONF}" ]]; then
        /sbin/pfctl -f "${PF_CONF}" >/dev/null 2>&1 || true
      fi
    fi
    rm -f "${ANCHOR_PATH}"
    echo "Removed pf anchor '${ANCHOR_NAME}'."
    ;;

  install|"")
    if [[ "$(id -u)" -ne 0 ]]; then
      echo "Error: must run as root to modify ${PF_CONF}" >&2
      exit 1
    fi
    if [[ ! -f "${PF_CONF}" ]]; then
      echo "Error: ${PF_CONF} not found." >&2
      exit 1
    fi

    mkdir -p "$(dirname "${ANCHOR_PATH}")"
    if [[ ! -f "${ANCHOR_PATH}" ]]; then
      printf '# Managed by NetworkMonitor netmon-daemon\n' > "${ANCHOR_PATH}"
      chmod 0644 "${ANCHOR_PATH}"
    fi

    if is_registered; then
      echo "pf anchor '${ANCHOR_NAME}' is already registered in ${PF_CONF}."
    else
      BACKUP="${PF_CONF}.netmon-backup.$(date +%Y%m%d%H%M%S)"
      cp -p "${PF_CONF}" "${BACKUP}"
      TMP_CONF="$(mktemp)"
      trap 'rm -f "${TMP_CONF}"' EXIT

      cp "${PF_CONF}" "${TMP_CONF}"
      {
        printf '\n# Managed by NetworkMonitor\n'
        grep -Eq "^[[:space:]]*anchor[[:space:]]+\"${ANCHOR_NAME}\"" "${TMP_CONF}" || echo "${ANCHOR_LINE}"
        grep -Eq "^[[:space:]]*load[[:space:]]+anchor[[:space:]]+\"${ANCHOR_NAME}\"[[:space:]]+from[[:space:]]+\"${ANCHOR_PATH}\"" "${TMP_CONF}" || echo "${LOAD_LINE}"
      } >> "${TMP_CONF}"

      if ! /sbin/pfctl -nf "${TMP_CONF}" >/dev/null 2>&1; then
        echo "Error: pfctl syntax validation failed; ${PF_CONF} was NOT modified (backup at ${BACKUP})." >&2
        exit 1
      fi

      cat "${TMP_CONF}" > "${PF_CONF}"
      chmod 0644 "${PF_CONF}"
      echo "Registered pf anchor '${ANCHOR_NAME}' in ${PF_CONF} (backup: ${BACKUP})."
    fi

    if /sbin/pfctl -f "${PF_CONF}" >/dev/null 2>&1; then
      echo "Reloaded pf configuration."
    else
      echo "Warning: pfctl -f ${PF_CONF} returned non-zero (pf may require manual reload)." >&2
    fi
    ;;

  *)
    echo "Usage: $0 [install|--check|--remove]" >&2
    exit 2
    ;;
esac
