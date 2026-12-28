# 同屏北京节点

这份脚本用于单台 Ubuntu 24.04 x86-64 主机。安装前需要将官方 LiveKit Server v1.14.1 放在 `/opt/tongping/livekit-1.14.1/livekit-server`。服务使用 Python 3.12 标准库、OpenSSL、systemd 和系统自带的 curl。启动过程中会重启本机的两项同屏服务，当前观看会中断。

## 部署与权限

在受信任的构建电脑上处理部署参数。保留仓库内的模板原样，限制根目录下私有文件夹的读取权限。已有队伍应从安全备份取回原密钥。新队伍可在仓库根目录执行以下命令，产生独立的随机密钥。文件已存在时创建会失败，以免覆盖。

```powershell
New-Item -ItemType Directory -Path private
python -c "from pathlib import Path; Path('private/SfuEndpoint.cs').open('xb').write(Path('client/SfuEndpoint.cs').read_bytes())"
python -c "import secrets, pathlib; p = pathlib.Path('private/team.bin'); p.open('xb').write(secrets.token_bytes(32))"
```

1. 在 `private/SfuEndpoint.cs` 中填写当前实例公网 IPv4 地址 `Host`。首次部署先保留 `Pin` 的占位值。
2. 在仓库根目录运行 `python -X utf8 server/prepare.py`。这个命令只生成 `private/install.sh`，不会连接服务器或改动模板。脚本仅含地址和队伍凭证的校验值。禁止将队伍密钥、入场凭证、签名密钥或 TLS 私钥放进命令历史或提交到仓库。
3. 只把生成的 `private/install.sh` 通过受信任的方式传到主机，在受保护的管理员目录使用 root 执行 `bash install.sh`。确认最后一行是 `TONGPING_READY`，将控制台输出 `PIN=` 后的指纹写入本地 `private/SfuEndpoint.cs` 的 `Pin`，再按[正式构建步骤](../README.md)编译客户端。

重复部署会保留现有密钥和证书。证书有效期约五年。公网地址变化或证书重新签发后需更新客户端。

公网入站只需以下三个端口，云防火墙规则需单独设置。保留原有运维访问方式。

| 协议 | 端口 | 用途 |
|---|---|---|
| TCP | 8443 | 固定证书的 TLS 入口，签发十分钟入场令牌，转发信令，并为通过队伍验证的客户端转发备用音视频 |
| TCP | 7881 | 媒体 TCP 备用通道 |
| UDP | 7882 | 媒体主通道 |

LiveKit 的 HTTP 管理端口 7880 仅监听回环。网关仅受理 `POST /join` 、白名单中的 RTC 信令路径和带认证的 `GET /media` 升级请求。音视频备用入口只连接本机主网卡的 LiveKit TCP 7881。物理网卡模式下客户端通过本机回环转发，直达该节点。若主线路无法建立，客户端将尝试 TCP 8443。无需公网 TURN 服务。信令与媒体仅在客户端和 SFU 之间加密。SFU 有能力读取和转发媒体，未启用端到端媒体加密。

同一队安装包对应同一个房间，十人上限含仅在线发现的用户。实名身份未经 Oopz 验证，昵称可重复。持有安装包的人可进入房间和订阅画面，切勿公开分发。替换队伍校验值后需要向队友重新分发使用新密钥编译的客户端。若怀疑签名密钥泄露，需要轮换服务端签名密钥并重启相关服务。

## 检查与停用

```sh
systemctl is-active tongping-sfu tongping-gate
ss -lntu | grep -E ':(8443|788[012]) '
curl --noproxy '*' -fsS http://127.0.0.1:7880/
openssl x509 -in /etc/tongping/tls.crt -outform DER | sha256sum
```

工作站可运行 `python test_gate.py` 做本地网关验证。实际画质和公网媒体连接需用两个客户端测试。

停用时运行以下命令，再撤销云防火墙中单独为同屏增加的三条入站规则。保留现有证书和配置，方便恢复。

```sh
systemctl disable --now tongping-gate.service tongping-sfu.service
```

需要恢复时执行 `systemctl enable --now tongping-sfu.service tongping-gate.service` 并恢复对应的云端规则。
