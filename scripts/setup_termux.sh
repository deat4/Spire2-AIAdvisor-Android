#!/data/data/com.termux/files/usr/bin/bash
set -e
export DEBIAN_FRONTEND=noninteractive

echo "=== [1/4] Upgrading Termux and installing proot-distro ==="
pkg upgrade -y -o Dpkg::Options::="--force-confnew"
pkg install -y -o Dpkg::Options::="--force-confnew" proot-distro

echo "=== [2/4] Installing Ubuntu (ARM64) ==="
proot-distro install ubuntu || true

echo "=== [3/4] Installing Python3 + PyTorch CPU + NumPy inside Ubuntu ==="
proot-distro login ubuntu -- bash -c '
set -e
export DEBIAN_FRONTEND=noninteractive
apt-get update
apt-get install -y python3 python3-pip python3-venv
python3 -m venv /root/spire-venv
/root/spire-venv/bin/pip install --upgrade pip -i https://pypi.tuna.tsinghua.edu.cn/simple
/root/spire-venv/bin/pip install numpy -i https://pypi.tuna.tsinghua.edu.cn/simple
/root/spire-venv/bin/pip install torch --index-url https://download.pytorch.org/whl/cpu
'

echo "=== [4/4] Creating one-word shortcut command: ai ==="
cat > "$PREFIX/bin/ai" << 'EOF'
#!/data/data/com.termux/files/usr/bin/bash
exec proot-distro login ubuntu --bind "$HOME/SpireAI:/spireai" -- /root/spire-venv/bin/python -u /spireai/local_ai_server.py
EOF
chmod +x "$PREFIX/bin/ai"

echo ""
echo "=============================================="
echo " ALL DONE! Type 'ai' to start local AI now!   "
echo "=============================================="
