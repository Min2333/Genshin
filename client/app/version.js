'use strict';
const TP_VERSION='1.7.6';
document.querySelectorAll('[data-version]').forEach(el=>{
 el.textContent='v'+TP_VERSION;
 el.title='同屏版本 v'+TP_VERSION;
});


