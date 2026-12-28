#!/bin/bash
set -euo pipefail
umask 077
ip='__PUBLIC_IP__'
digest='__PROOF_HASH__'
bin=/opt/tongping/livekit-1.14.1/livekit-server
[[ $EUID == 0 && -x "$bin" && "$digest" =~ ^[a-f0-9]{64}$ ]]
python3 -c 'import ipaddress,sys; assert ipaddress.IPv4Address(sys.argv[1]).is_global' "$ip"
dir=/etc/tongping
install -d -m700 "$dir"
cd "$dir"
if [[ ! -f secret ]]; then openssl rand -hex 32 > secret; fi
if [[ ! -f tls.key ]]; then
  [[ ! -f tls.crt ]]
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 1825 -subj /CN=TongPing -addext "subjectAltName=IP:$ip" -keyout tls.key -out tls.crt
fi
openssl x509 -in tls.crt -noout -checkip "$ip" | grep -q 'does match'
pin=$(openssl x509 -in tls.crt -outform DER | sha256sum | cut -d' ' -f1)
echo "PIN=$pin"
secret=$(cat secret)
[[ "$secret" =~ ^[a-f0-9]{64}$ ]]
echo "$digest" > digest
cat > livekit.yaml <<YAML
port: 7880
bind_addresses: ["127.0.0.1"]
rtc:
  tcp_port: 7881
  udp_port: 7882
  node_ip: "$ip"
  use_external_ip: false
  stun_servers: ["$ip:7882"]
turn:
  enabled: false
room:
  auto_create: true
  max_participants: 10
keys:
  tongping: "$secret"
logging:
  level: warn
YAML
cat > gate.py <<'PY'
import asyncio as a, base64, hashlib, hmac, json, os, re, ssl, time, uuid
from pathlib import Path
from collections import OrderedDict
root=Path(os.environ['CREDENTIALS_DIRECTORY'])
secret=(root/'secret').read_bytes().strip()
expected=(root/'digest').read_text().strip()
rates=OrderedDict()
def allowed(ip):
    now=time.monotonic()
    start,n=rates.pop(ip,(now,0))
    if start+60<now:
        start,n=now,0
    rates[ip]=start,n+1
    if len(rates)>2048:
        rates.popitem(last=False)
    return n<90
def enc(raw):
    return base64.urlsafe_b64encode(raw).rstrip(b'=')
def issue(obj):
    proof=obj.get('proof','')
    if not re.fullmatch('[a-f0-9]{64}',proof) or not hmac.compare_digest(hashlib.sha256(proof.encode()).hexdigest(),expected):
        return None
    name=''.join(c for c in str(obj.get('name','')) if c.isprintable()).strip()[:42] or 'Player'
    now=int(time.time())
    video=dict(room='tongping',roomJoin=True,canPublish=True,canSubscribe=True,canPublishData=True,
               canUpdateOwnMetadata=True,canPublishSources=['screen_share','screen_share_audio'])
    data=dict(iss='tongping',sub=uuid.uuid4().hex,name=name,nbf=now-15,iat=now,exp=now+600,video=video)
    msg=enc(b'{"alg":"HS256","typ":"JWT"}')+b'.'+enc(json.dumps(data).encode())
    return (msg+b'.'+enc(hmac.digest(secret,msg,'sha256'))).decode()
async def reply(w,status,obj):
    body=json.dumps(obj).encode()
    w.write(('HTTP/1.1 %s\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: %d\r\n\r\n'%(status,len(body))).encode()+body)
    await w.drain()
async def pipe(reader,writer):
    while chunk:=await a.wait_for(reader.read(32768),300):
        writer.write(chunk)
        await a.wait_for(writer.drain(),30)
async def serve(r,w):
    upstream=None
    tasks=[]
    try:
        async with a.timeout(10):
            if not allowed(w.get_extra_info('peername')[0]):
                return await reply(w,'429 Too Many Requests',{})
            header=await r.readuntil(b'\r\n\r\n')
            line,*fields=header[:-4].decode('ascii').split('\r\n')
            method,target,proto=line.split(' ')
            if proto!='HTTP/1.1' or not re.fullmatch('[!-~]+',target):
                return
            headers={}
            for field in fields:
                key,val=field.split(':',1)
                key=key.lower()
                if key in headers or not re.fullmatch('[a-z0-9-]+',key) or not re.fullmatch('[ -~]*',val):
                    return
                headers[key]=val.strip()
            if 'transfer-encoding' in headers:
                return
            size=int(headers.get('content-length','0'))
            if method=='POST' and target=='/join' and 0<size<=1024:
                token=issue(json.loads(await r.readexactly(size)))
                if token:
                    return await reply(w,'200 OK',dict(token=token))
                return await reply(w,'403 Forbidden',{})
            if method=='GET' and target=='/media' and size==0:
                proof=headers.get('x-tp-proof','')
                if not re.fullmatch('[a-f0-9]{64}',proof) or not hmac.compare_digest(hashlib.sha256(proof.encode()).hexdigest(),expected):
                    return await reply(w,'403 Forbidden',{})
                if headers.get('upgrade','')!='tp-rtc' or headers.get('connection','').lower()!='upgrade':
                    return await reply(w,'400 Bad Request',{})
                peer,upstream=await a.open_connection('127.0.0.1',7881)
                w.write(b'HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: tp-rtc\r\n\r\n')
                await w.drain()
            else:
                path=target.partition('?')[0]
                ws=path in ('/rtc','/rtc/v1')
                if method!='GET' or size!=0 or (not ws and path not in ('/rtc/validate','/rtc/v1/validate')):
                    return await reply(w,'404 Not Found',{})
                lines=[line,'Host: 127.0.0.1:7880']
                if ws:
                    if headers.get('upgrade','').lower()!='websocket' or 'sec-websocket-key' not in headers:
                        return await reply(w,'400 Bad Request',{})
                    lines+=['Upgrade: websocket','Connection: Upgrade']
                else:
                    lines+=['Connection: close']
                for field in ('sec-websocket-key','sec-websocket-version','sec-websocket-protocol','authorization','user-agent'):
                    if field in headers:
                        lines.append(field+': '+headers[field])
                peer,upstream=await a.open_connection('127.0.0.1',7880)
                upstream.write(('\r\n'.join(lines)+'\r\n\r\n').encode())
                await upstream.drain()
                response=await peer.readuntil(b'\r\n\r\n')
                w.write(response)
                await w.drain()
                if not ws or not response.startswith(b'HTTP/1.1 101 '):
                    return await pipe(peer,w)
        tasks=[a.create_task(pipe(r,upstream)),a.create_task(pipe(peer,w))]
        await a.wait(tasks,return_when=a.FIRST_COMPLETED)
    except Exception:
        pass
    finally:
        for task in tasks:
            task.cancel()
        if tasks:
            await a.gather(*tasks,return_exceptions=True)
        if upstream:
            upstream.close()
        w.close()
async def main():
    tls=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.minimum_version=ssl.TLSVersion.TLSv1_2
    tls.load_cert_chain(root/'tls.crt',root/'tls.key')
    gateway=await a.start_server(serve,'0.0.0.0',8443,ssl=tls,ssl_handshake_timeout=6,limit=24576)
    async with gateway:
        await gateway.serve_forever()
if __name__=='__main__':
    a.run(main())
PY
# LiveKit's TCP mux binds the primary NIC and may omit loopback.
python3 - <<'LAN'
from pathlib import Path
path=Path('gate.py')
s=path.read_text()
import json,subprocess,ipaddress
dev=json.loads(subprocess.check_output(['ip','-j','-4','route','show','default']))[0]['dev']
info=json.loads(subprocess.check_output(['ip','-j','-4','addr','show','dev',dev]))[0]['addr_info']
lan=next(x['local'] for x in info if x['scope']=='global' and x['family']=='inet')
assert ipaddress.IPv4Address(lan).is_private
n=s.replace("a.open_connection('127.0.0.1',7881)","a.open_connection(%r,7881)"%lan)
assert n!=s
path.write_text(n)
LAN
python3 -m py_compile gate.py
install -m644 gate.py /opt/tongping/gate.py
for unit in sfu gate; do
  path=/etc/systemd/system/tongping-$unit.service
  {
    echo '[Unit]'
    echo 'After=network-online.target'
    echo 'Wants=network-online.target'
    if [[ "$unit" == gate ]]; then
      echo 'After=tongping-sfu.service'
      echo 'Wants=tongping-sfu.service'
      run='/usr/bin/python3 -I /opt/tongping/gate.py'
      files='secret digest tls.key tls.crt'
    else
      run="$bin --config %d/livekit.yaml"
      files=livekit.yaml
    fi
    echo '[Service]'
    for f in $files; do echo "LoadCredential=$f:$dir/$f"; done
    echo "ExecStart=$run"
    cat <<'UNIT'
DynamicUser=yes
NoNewPrivileges=yes
PrivateTmp=yes
PrivateDevices=yes
ProtectSystem=strict
ProtectHome=yes
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectControlGroups=yes
CapabilityBoundingSet=
Restart=on-failure
RestartSec=3
TimeoutStopSec=12
LimitNOFILE=65536
[Install]
WantedBy=multi-user.target
UNIT
  } > "$path"
  chmod 644 "$path"
done
systemctl daemon-reload
systemctl enable --quiet tongping-sfu tongping-gate
systemctl restart tongping-sfu tongping-gate
sleep 2
systemctl is-active tongping-sfu tongping-gate
curl --noproxy '*' -fsS --max-time 3 http://127.0.0.1:7880/
python3 - <<'PY'
import ssl,http.client
ctx=ssl.create_default_context(cafile='tls.crt')
ctx.check_hostname=False
cn=http.client.HTTPSConnection('127.0.0.1',8443,context=ctx,timeout=4)
cn.request('POST','/join',body=b'{}')
assert cn.getresponse().status==403
print(' GATE_REJECT_OK')
PY
ss -lntu | grep -E ':(8443|788[012]) '
echo TONGPING_READY
# end
