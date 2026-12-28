'use strict';
// One SFU subscription carries synchronized audio and video on the same WebRTC transport.
const AVSync={status:x=>({label:x.paused?'已暂停':x.video?.muted?'未收听声音':'WebRTC 自动同步'})};
