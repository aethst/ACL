#!/bin/bash
set -x
ls -la /root/acl-linux 2>/dev/null
for c in cpio mkfs.ext4 expect python3 gperf gettext pkg-config bison flex bc make cmake meson ninja qemu-system-x86_64 losetup grub-install xorriso mtools; do
  printf '%-20s %s\n' "$c" "$(command -v $c || echo MISSING)"
done
echo "--- dev packages ---"
dpkg -l | awk '/^ii/ {print $2}' | grep -E '^(libcap-dev|libmount-dev|libseccomp-dev|libpam0g-dev|libaudit-dev|libkmod-dev|libcryptsetup-dev|libgcrypt20-dev|liblz4-dev|libzstd-dev|liblzma-dev|libacl1-dev|libattr1-dev|libpcre2-dev|libncurses-dev|texinfo|autoconf|automake|libtool|gperf|gettext|build-essential|pkg-config|bison|flex|bc)$' | sort
echo "--- sources ---"
cat /etc/apt/sources.list 2>/dev/null; ls /etc/apt/sources.list.d/ 2>/dev/null; cat /etc/apt/sources.list.d/*.sources 2>/dev/null
echo "--- net ---"
curl -sI --max-time 20 https://mirrors.tuna.tsinghua.edu.cn/gnu/bash/ | head -3
curl -s --max-time 30 https://mirrors.tuna.tsinghua.edu.cn/gnu/bash/ | grep -o 'bash-[0-9.]*\.tar\.gz' | sort -uV | tail -3
echo "--- disk/mem ---"
df -h /root /mnt/h
free -g
