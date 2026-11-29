#!/bin/bash
# Give a cloned VM its own identity. Linked clones inherit the parent's
# machine-id and SSH host keys, which causes journald/DHCP collisions and
# makes every clone present the same host fingerprint.
# Usage: sudo bash reset-identity.sh
set -euo pipefail

rm -f /etc/machine-id
systemd-machine-id-setup

rm -f /etc/ssh/ssh_host_*
ssh-keygen -A

systemctl restart ssh

echo "machine-id: $(cat /etc/machine-id)"
