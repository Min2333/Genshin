"""TLS loopback smoke test of the embedded gateway. Never contacts the real server."""
import asyncio as a
import base64
import hashlib
import hmac
import json
import os
import re
import secrets
import shutil
import ssl
import subprocess
import tempfile
from pathlib import Path

source = Path(__file__).with_name("install.sh").read_text(encoding="utf8")
gate, check = re.findall(r"<<'PY'\n(.*?)\nPY\n", source, re.S)
compile(check, 'installation_check', 'exec')
openssl = shutil.which('openssl') or 'C:/Program Files/Git/usr/bin/openssl.exe'
# shutil.which() on Windows returns backslashes. Git for Windows may be
# installed away from C: and its openssl.exe cannot resolve /usr/ssl by itself.
exe = Path(openssl).resolve()
if os.name == 'nt' and exe.parent.name.lower() == 'bin' and exe.parent.parent.name.lower() in ('usr', 'mingw64'):
    config = exe.parent.parent.parent / 'mingw64' / 'etc' / 'ssl' / 'openssl.cnf'
    if config.is_file():
        os.environ.setdefault('OPENSSL_CONF', str(config))

async def main(root):
    secret, proof = secrets.token_hex(32), secrets.token_hex(32)
    (root/'secret').write_text(secret)
    (root/'digest').write_text(hashlib.sha256(proof.encode()).hexdigest())
    os.environ['CREDENTIALS_DIRECTORY']=str(root)
    ip='127.0.0.1'
    subprocess.run([openssl,'req','-x509','-newkey','ec','-pkeyopt','ec_paramgen_curve:prime256v1',
                    '-nodes','-days','1','-subj','/CN=TongPing','-addext','subjectAltName=IP:'+ip,
                    '-keyout','tls.key','-out','tls.crt'],cwd=root,check=True)
    msg=subprocess.check_output([openssl,'x509','-in','tls.crt','-noout','-checkip',ip],cwd=root)
    assert b'does match' in msg
    async def echo(r,w):
        request=await r.readuntil(b'\r\n\r\n')
        assert b'/rtc/v1?access_token=demo ' in request
        w.write(b'HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n\r\n')
        await w.drain()
        w.write(await r.readexactly(4))
        await w.drain()
        w.close()
    dummy=await a.start_server(echo,ip,0)
    async def echo_media(r,w):
        w.write(await r.readexactly(6));await w.drain();w.close()
    local=await a.start_server(echo_media,ip,0)
    gate_test=gate.replace("a.open_connection('127.0.0.1',7881)","a.open_connection('127.0.0.1',%d)"%local.sockets[0].getsockname()[1])
    ns={'__name__':'test'}
    exec(gate_test.replace("a.open_connection('127.0.0.1',7880)","a.open_connection('127.0.0.1',%d)"%dummy.sockets[0].getsockname()[1]),ns)
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(root/'tls.crt',root/'tls.key')
    client=ssl.create_default_context(cafile=str(root/'tls.crt'))
    server=await a.start_server(ns['serve'],ip,0,ssl=ctx)
    async def connect():
        return await a.open_connection(ip,server.sockets[0].getsockname()[1],ssl=client)
    async def request(path,proof):
        r,w=await connect()
        body=json.dumps(dict(name='测试 1',proof=proof)).encode()
        w.write(('POST %s HTTP/1.1\r\nHost: test\r\nContent-Length: %d\r\n\r\n'%(path,len(body))).encode()+body)
        await w.drain()
        result=await r.read()
        w.close()
        return result
    async with server, dummy, local:
        for auth,up,result in [('bad','tp-rtc',403),(proof,'bad',400),(proof,'tp-rtc',101)]:
            r,w=await connect()
            w.write(('GET /media HTTP/1.1\r\nHost: test\r\nUpgrade: %s\r\nConnection: Upgrade\r\nX-TP-Proof: %s\r\n\r\n'%(up,auth)).encode());await w.drain()
            assert (b'HTTP/1.1 %d '%result) in await r.readuntil(b'\r\n\r\n')
            if result==101:
                w.write(b'\x00\x04ping');await w.drain()
                assert await r.readexactly(6)==b'\x00\x04ping'
            w.close()
        print('PASS authenticated media upgrade, invalid credentials, wrong protocol and framed echo')
        assert b'403 Forbidden' in await request('/join','0'*64)
        assert b'404 Not Found' in await request('/twirp',proof)
        response=await request('/join',proof)
        header,body=response.split(b'\r\n\r\n')
        assert ('Content-Length: %d'%len(body)).encode() in header
        jwt=json.loads(body)['token']
        hdr,payload,sig=jwt.split('.')
        assert hmac.digest(secret.encode(),(hdr+'.'+payload).encode(),'sha256')==base64.urlsafe_b64decode(sig+'===')
        claims=json.loads(base64.urlsafe_b64decode(payload+'==='))
        assert claims['name']=='测试 1' and claims['video']['room']=='tongping'
        assert not claims['video'].get('roomAdmin')
        assert claims['exp']-claims['iat']==600
        assert claims['video']['canPublishSources']==['screen_share','screen_share_audio']
        r,w=await connect()
        w.write(b'GET /rtc/v1?access_token=demo HTTP/1.1\r\nUpgrade: websocket\r\nSec-WebSocket-Key: demo\r\n\r\n')
        await w.drain()
        assert b'101 Switching' in await r.readuntil(b'\r\n\r\n')
        w.write(b'ping')
        await w.drain()
        assert await r.readexactly(4)==b'ping'
        w.close()
        assert sum(ns['allowed']('dummy') for _ in range(100))==90
    print('PASS TLS, /join rejection and success, JWT signature and claims, path filtering, WS tunnel, per-IP quota')
with tempfile.TemporaryDirectory(dir=Path(__file__).parent) as temp:
    a.run(a.wait_for(main(Path(temp)),15))
