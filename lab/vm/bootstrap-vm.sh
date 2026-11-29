#!/bin/bash
# Configure a cloned lab VM: hostname + static address on the internal NIC.
# Usage: sudo bash bootstrap-vm.sh <hostname> <ipv4-address>
set -euo pipefail

HOST="${1:?hostname required}"
IP="${2:?ipv4 address required}"

hostnamectl set-hostname "$HOST"

# Replace the installer config, which matches enp0s3 by the ORIGINAL MAC address.
# Clones get a new MAC, so that match never fires and dracut's catch-all DHCP
# config takes over instead. Match by name.
cat > /etc/netplan/00-installer-config.yaml <<EOF
network:
  version: 2
  ethernets:
    enp0s3:
      dhcp4: true
      dhcp6: true
EOF

# Static address on the internal NIC. No DHCP server exists on that segment, so
# any DHCP attempt would stall systemd-networkd-wait-online at boot.
cat > /etc/netplan/60-internal.yaml <<EOF
network:
  version: 2
  ethernets:
    enp0s8:
      dhcp4: false
      dhcp6: false
      accept-ra: false
      addresses: [$IP/24]
EOF

chmod 600 /etc/netplan/00-installer-config.yaml /etc/netplan/60-internal.yaml

# Fail before applying if the YAML is invalid.
netplan generate
netplan apply

echo "configured $HOST with $IP on enp0s8"
