# 部署中继流量统计

以下步骤适用于运行 RustDesk Server OSS 1.1.16、容器名为 `hbbr` 的 Linux Docker 部署。准备好 SSH 管理入口以及旧版 `hbbr` 的备份，再按现有部署方式替换中继二进制。

## 构建带流量日志的 hbbr

应用 [中继流量补丁](rd-hbbr-1.1.16-traffic.patch)，使用 RustDesk Server 官方构建所用的 Linux musl 目标。示例以 x86_64 为例。在构建主机运行以下命令。

```bash
git clone --branch 1.1.16 --depth 1 --recurse-submodules https://github.com/rustdesk/rustdesk-server.git
cd rustdesk-server
git apply --check /path/to/rd-hbbr-1.1.16-traffic.patch
git apply /path/to/rd-hbbr-1.1.16-traffic.patch
rustup target add x86_64-unknown-linux-musl
CC_x86_64_unknown_linux_musl=musl-gcc RUSTFLAGS='-C target-feature=+crt-static' cargo build --locked --release --bin hbbr --target x86_64-unknown-linux-musl
```

构建主机需要 Rust、musl 开发工具以及上游依赖要求的构建工具。产物为 `target/x86_64-unknown-linux-musl/release/hbbr`。应用补丁后，每条中继会话结束时会写一条 `relay_traffic` 摘要。

## 配置专用 SSH 账号

在服务器上进入仓库的 relay-server 目录。首次配置时，创建 `rd-relay-stats` 系统账号，安装只读统计脚本。若账号已经存在，请核对其主目录、登录 shell 及权限，再继续后面的步骤。

```bash
sudo useradd --system --user-group --no-create-home --home-dir /var/lib/rd-relay-stats --shell /bin/sh rd-relay-stats
sudo install -d -o root -g root -m 0755 /var/lib/rd-relay-stats /var/lib/rd-relay-stats/.ssh
sudo install -o root -g root -m 0755 relay-traffic-feed.sh /usr/local/sbin/rustdesk-relay-traffic-feed
sudo visudo -f /etc/sudoers.d/rustdesk-relay-traffic
```

在 sudoers 文件里添加一条规则，这条规则仅允许以 root 身份执行固定命令，且禁止传入参数。

```text
rd-relay-stats ALL=(root) NOPASSWD: /usr/local/sbin/rustdesk-relay-traffic-feed ""
```

用 `sudoedit /var/lib/rd-relay-stats/.ssh/authorized_keys` 编辑授权文件。为每台 Windows 电脑追加一行，把示例中的公钥及备注替换为该电脑的实际公钥完整一行。保留原有记录。

```text
restrict,command="/usr/bin/sudo -n /usr/local/sbin/rustdesk-relay-traffic-feed" ssh-ed25519 <public-key> <device-label>
```

确保授权文件由 `root` 拥有，权限为 `0644`。专用账号只需这条固定命令的 sudo 权限。程序只返回结束时间、转发字节数、会话时长和平均速率。

## 配置 Windows 指示器

1. 安装 Windows OpenSSH 客户端。在每台电脑生成独立 Ed25519 密钥，把公钥交给服务器管理员进行上述授权。
2. 在 `%LOCALAPPDATA%\RustDeskLinkIndicator` 下把专用私钥保存为 `relay-feed-ed25519`，把实际服务器主机名或 IPv4 地址写入 `relay-source.txt`。
3. 在首次连接时通过可信途径核对 SSH 主机指纹。将下面的示例主机名换成实际地址，在 PowerShell 连接。

   ```powershell
   $key = Join-Path $env:LOCALAPPDATA 'RustDeskLinkIndicator\relay-feed-ed25519'
   $relayHost = 'relay.example.com'
   ssh -F none -T -i $key -o IdentitiesOnly=yes "rd-relay-stats@$relayHost"
   ```

   看到 `rd-relay-traffic-v1` 后即可打开指示器的 **中继流量** 窗口。自动刷新依赖非交互 SSH 登录。
