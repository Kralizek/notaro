#!/usr/bin/env bash
set -euo pipefail

# The legacy ip_tables module can exist without the legacy NAT table. Docker
# must use the nft-backed compatibility frontend on modern laptop/CI kernels.
# Do this after Docker's feature, before its daemon starts.
update-alternatives --set iptables /usr/sbin/iptables-nft
update-alternatives --set ip6tables /usr/sbin/ip6tables-nft
iptables --version | grep -q '(nf_tables)'
ip6tables --version | grep -q '(nf_tables)'
