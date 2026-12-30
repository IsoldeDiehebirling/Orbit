function pairedPortrait(code,original,dark=false){
 code=String(code).toLowerCase();
 if(!original||(code==='hkg')===!!dark)return original;
 const palettes={
 lax:'aa72d2:09164c fd7f92:323c9e ffac73:7756c8 ffd899:f58397 d34f6d:614bb0 fff7c9:a792f8 ffdf74:a464db ffe594:8b53c9 ea6a85:7156ba c6517b:483281 813783:21245b ffb17e:868bfa fe8381:3760cc b9559e:202a78 5c295c:171539 341f4f:080d2a 4f255b:1e174a 321e4a:080e2f fff5cb:8b95f2 ef8579:9559a8 fff2c1:acf7ff fff2d9:b9e6ff e75a6a:5875de 8f3368:281956 48204e:101239 542053:191842 532153:171644',
 hnd:'49aeff:06164c a3e5ff:334eaf ffedf2:af7fe9 ffc7d7:ee8ebe 738bd7:365baf 4467b7:233580 514493:171a58 cfdefd:6a8bdc 5a83dc:3349a3 6389c6:4952bc 536ab3:373d9a 2e367e:1a1d69 374c98:24378a 414077:111b66 9eaff6:6051ab f8faff:dbf5ff dee9ff:99b8ff 99aee8:535db1 444b89:161d4a ffe2d4:ffe79a 526ccd:3547b3 7495e8:585ddb fccce5:ff94b6 e64042:ff5e21 d12331:ff7c35 fff8eb:ffebad e04648:fd6939 ffdfcf:fffec6 a91d32:c23430 652c68:391544 763459:43164e ff99bf:c75eac ffd1e8:f694ca ffb1d4:da75b8 ffd6de:ffbce3',
 sin:'28c3cb:041841 9eeacb:135888 fdebba:15abc1 74cfd3:9caedd ffffff:f7fcff eafdff:bbe2ff b7eafb:78a7f6 46c9b8:219bbd 2494ad:2454a0 135191:091e65 38bad2:149bb6 1784a9:135cb6 145380:07235d 177d99:0a4485 0c4464:121e54 90ca59:429e8a 399e70:116166 18737a:0c3041 faffed:3e83bc 6ac6bd:2b86a0 4597ab:164e82 f0fff0:9effff e2faf4:94ddff 4688ae:ffedd6 e0faff:68d4ff 94fffa:98ffed ffc775:fff398 effffb:fffad9 1b7794:025c8f 288e65:3dafa0 5ce0cb:38a9d4 c4faf0:9dfcfa a3daef:689bf6 1a7665:0b4b50 15586a:0d365a 13615d:081938',
 hkg:'223caf:52a1f4 7160dd:92dbff ff8da7:ffe9cf af87f7:ffefa3 ffd0b9:fff685 fbaccc:ffefc2 a58af3:fcfbfc 313688:599dcd 444585:529ac2 292d6b:286ba8 6d80f7:85eafa 4265e7:27bbeb 173ca0:2269ba 394590:84d6fc 525dc8:348bd4 162973:174787 94aaff:a9edff 3661e7:3397d2 1b2671:2474a8 8360b7:7fb0c8 584baf:63a7bd 222874:2b5e94 ffdaaa:93dcff 7aebff:98cffd d3eeff:f9feff 2c358f:215ab6 a3caff:c6efff ffe6b0:fff8df a6ddff:d4faff ffa6ca:b6ecff 9ae6ff:fff4c5 ff6562:ef3f39',
 tao:'2586f5:061552 76d6fb:33489d cefbff:996dda 8ce3f8:f39f96 59ebf7:6790ef 16acdc:2858ca 0a54ce:0d1e65 ffb04d:fff587 ff6635:fb6a42 bf2132:c0233d a6312f:f65c39 751f3b:701f54 6284a0:515cc1 2f4e72:152560 75bdda:4b49a4 519fbf:34357a 258f85:153469 f8ece5:ffc478 d76b41:cd3850 7287a2:a0305d 1d9481:172d5a 9ff8ee:7c99ee 185f9e:192769 f6f4e9:ffc79f f8fee6:feceb6 91a7ac:4d6abe f9f0de:9ba6ff fcce87:ffad4e f5ecc7:ffed9a e99d68:ff9925 a23627:ca422a 522638:451d39 812435:952341 ff884a:ff7456 ffbc60:ffed8b 206b9f:242c72 e3fcfd:a5e8ff'
 };
 if(!Object.hasOwn(palettes,code))return original;
 let m=Object.fromEntries(palettes[code].split(' ').map(p=>p.split(':'))),s=original.replace(/#([a-f0-9]{6})"/g,(t,k)=>m[k]?'#'+m[k]+'"':t);
 const B=(x,y,r,c,o=1)=>'<circle cx="'+x+'" cy="'+y+'" r="'+r+'" fill="#'+c+'" opacity="'+o+'"/>',
 L=(d,c='fff4bf',w=1.5)=>'<path d="'+d+'" fill="none" stroke="#'+c+'" stroke-linecap="round" stroke-width="'+w+'"/>',
 moon=(x,y,r,full=false)=>B(x,y,r*1.63,'adcaff',.094)+B(x,y,r*1.25,'cdedff',.13)+(full?B(x,y,r,'fffde5'):'<path d="M-2 -8.78A9 9 0 1 0 8.78 2A7.76 7.76 0 0 1 -2 -8.78Z" fill="#fffce2" transform="translate('+x+' '+y+') scale('+(r/9).toFixed(2)+')"/>'),
 cut=(re,a='')=>s=s.replace(re,a),
 at=(t,v)=>cut(t,v+t);
 if(dark){
 let stars=L('M14 24h.1M38 8h.1M74 23h.1M81 33h.1M40 19h.1M18 41h.1M80 38h4m-2-2v4'+(code==='hnd'?'M23 15h3m-1.5-1.5v3':'M49 12h4m-2-2v4'),'fff8ef',1.25);
 cut('sky)"/>','sky)"/>'+stars);
 }
 if(code==='lax'){
 cut(/<circle cx="61"[^>]+\/><circle cx="61"[^>]+\/>/,moon(63,35,10,true));
 cut(/<path d="M62 22[^>]+\/>/);
 at('<path d="M0 65H96',L('M57 62h3m4 0h2m4-1h2m4-2h4m3-2h3m1-2h2','ffd3a0',1.7));
 at('<path d="M0 66Q',L('M75 68h7m-14 4h10m-5 3h3m-16 3h5','ffbf96',1.16));
 }else if(code==='hnd'){
 cut(/<circle cx="54"[^>]+\/>/,moon(54,20,9));
 cut('fill="#fff" opacity="0.69"','fill="#a0aaf8" opacity="0.44"');
 at('<path d="M57 73C',B(69,50,19,'ff7951',.24)+L('M44 67h3m3-5h2m-4 8h3m28-8h2m6 1h2','ffc46b',1.76));
 at('<path d="M0 53L',L('M64 49h10M67 34h4M69 13v3M59 76h12m-12 3h6','ffce88',1.52));
 }else if(code==='sin'){
 cut(/<circle cx="26" cy="19"[^>]+\/>/,moon(27,17,7));
 at('<path d="M0 64Q',L('M31 26Q60 27 85 18','fff5a3',1.9));
 at('<path d="M7 78Q',L('M39 69h7m8 1h10m6 1h4m-31 4h5m8 2h5m6 1h5m-30 4h4','ffe89d',1.54));
 }else if(code==='tao'){
 cut('fill="#fff" opacity="0.82"','fill="#687bc8" opacity="0.46"');
 cut(/<path d="M25 15[^>]+\/>/);
 at('<path d="M0 54Q',moon(27,21,8.4));
 at('<path d="M10 69',L('M35 74h12m5 0h8m-21 3h7m5 1h5m-12 4h10m-7 3h3','ffbf73',1.48)+L('M28 47q5 3 14 2h15q8 1 13-2M33 33Q41 36 49 35T66 33','ffdd80',1.18));
 }else{
 cut(/<circle cx="49"[^>]+\/><path d="M49 10[^>]+\/><path d="M13 28[^>]+\/>/,B(48,22,15,'fff799',.37)+B(48,22,11,'fffbca')+'<path d="M2 35Q10 31 16 33Q19 29 26 33L47 35ZM60 20Q69 19 73 16Q81 14 84 18L95 19Z" fill="#fff" opacity=".75"/>');
 }
 return s.replaceAll('m5'+code,'m5'+code+'x')
}

