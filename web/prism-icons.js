'use strict';
(()=>{
const glyphs={
 subscription:'<path d="M7.1 17H6a4.6 4.6 0 0 1-.5-9.1 6.7 6.7 0 0 1 12.9-.4 4.9 4.9 0 0 1-.1 9.7h-1.4M12 11v10m-3.5-3.6L12 21l3.5-3.6"/>',
 documentStack:'<path d="M6.5 4.7A2.2 2.2 0 0 1 8.7 2.5h6l4.8 4.8v8A2.2 2.2 0 0 1 17.3 17.5H8.7a2.2 2.2 0 0 1-2.2-2.2zM14.5 2.7V6a1.5 1.5 0 0 0 1.5 1.5h3M3 7.2v10.5a3.4 3.4 0 0 0 3.5 3.5H16M10 10h6m-6 3.5h4"/>',
 calendar:'<rect x="2.8" y="4.6" width="18.4" height="16.6" rx="3.3"/><path d="M7.6 2.3v5m8.8-5v5M3 10.3h18m-13.6 5h2m4 0h2"/>',
 migrate:'<path d="M3 9V5.5A2.5 2.5 0 0 1 5.5 3h13A2.5 2.5 0 0 1 21 5.5V9M3 15v3.5A2.5 2.5 0 0 0 5.5 21h13a2.5 2.5 0 0 0 2.5-2.5V15M3 12h13m-4-4 4 4-4 4"/>',
 orbitPath:'<circle cx="4.5" cy="16.5" r="2.25"/><circle cx="19.5" cy="16.5" r="2.25"/><path d="M4.5 11.6a7.5 7.5 0 0 1 15 0" stroke-dasharray="2.5 3.1"/>',
 smartLine:'<path d="M10 3c1.1 6.5 1.5 7.2 7.8 9-6.3 1.5-6.7 2.5-7.8 9-1.3-6.5-1.8-7.5-8-9 6.2-1.8 6.7-2.5 8-9Z"/><path d="M19.2 2v5.5M16.5 4.75H22m-2.8 12v4M17.2 18.7h4"/>',
 verify:'<circle cx="10.5" cy="10.5" r="7.6"/><path d="m7.2 10.4 2.3 2.4 4.3-4.8m2.4 8 5.1 5.1"/>',
 hub:'<rect x="2.2" y="3.4" width="19.6" height="7" rx="3.5"/><rect x="2.2" y="13.6" width="19.6" height="7" rx="3.5"/><g fill="currentColor" stroke="none"><circle cx="6.3" cy="6.9" r="2"/><circle cx="17.7" cy="17.1" r="2"/></g>',
 branches:'<path d="M5.5 6.8v10.4M5.5 12h6.8a6 6 0 0 0 6-6"/><circle cx="5.5" cy="4.5" r="2.3"/><circle cx="5.5" cy="19.5" r="2.3"/><circle cx="18.3" cy="4.5" r="2.3"/>',
 appgraph:'<rect x="2.4" y="3" width="19.2" height="18" rx="4"/><path d="M2.8 8.5h18.5M6.5 5.8h.1m2.8 0h.1M7 16.7v-2m5 2v-5m5 5v-3"/>',
 compare:'<path d="M8 3H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h4M16 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4M12 2v20M5.4 11h3m8.1 0h3M18 9.5v3"/>',
 switches:'<path d="M3 5.5h5m4 0h9M3 12h10m4 0h4M3 18.5h5m4 0h9"/><circle cx="10" cy="5.5" r="2"/><circle cx="15" cy="12" r="2"/><circle cx="10" cy="18.5" r="2"/>',
 note:'<path d="M5.5 2.5h8L20 9v10a2.5 2.5 0 0 1-2.5 2.5h-12A2.5 2.5 0 0 1 3 19V5a2.5 2.5 0 0 1 2.5-2.5ZM13 3v6h6M7.5 12.8h8M7.5 16.5h5.5"/>',
 pinTool:'<path d="m8 16-5.4 5.4m3.8-11.2 7.3-5.1-.3-2.1 1.3-1.1 7.4 7.4-1.1 1.3-2.1-.3-5.1 7.3.2 3-10.6-10.6z"/>',
 shield:'<path d="M12 2.3c2.7 1.8 5.2 2.5 8.3 3v5.9c0 5.4-4.3 8.9-8.3 10.5-4-1.6-8.3-5.1-8.3-10.5V5.3c3.1-.5 5.6-1.2 8.3-3Z"/><path d="m8.3 11.9 2.6 2.7 5-5.3"/>',
 signal:'<path d="M3 18v1M8.8 13v6M14.8 8v11M20.6 4v15" stroke-width="2.8"/>',
 repair:'<path d="M11 4a8.5 8.5 0 0 1 9.1 13.2M13 20A8.5 8.5 0 0 1 3.9 6.8M2.8 3.6l.4 4.7 4.5-.4M21.2 20.4l-.4-4.7-4.5.4M9 12h6m-3-3v6"/>',
 disk:'<rect x="2.4" y="4.1" width="19.2" height="15.8" rx="4"/><path d="M2.5 13.2h19M6 16.6h.1M9.4 16.6h.1"/>',
 power:'<path d="M12 2v10M6.1 5.8a9 9 0 1 0 11.8 0"/>',
 plus:'<path d="M12 4v16M4 12h16"/>',
 more:'<g fill="currentColor" stroke="none"><circle cx="4.8" cy="12" r="1.85"/><circle cx="12" cy="12" r="1.85"/><circle cx="19.2" cy="12" r="1.85"/></g>',
 mini:'<rect x="2" y="4" width="20" height="16" rx="4"/><rect x="12" y="11" width="7" height="6" rx="1.5" fill="currentColor" stroke="none"/>',
 arrow:'<path d="M5 12h14m-6-6 6 6-6 6"/>',
 tray:'<path d="M5 12h14"/>',

 popout:'<path d="M14 3.5h6.5V10m0-6.5-8 8M10 5.7H6.2A2.7 2.7 0 0 0 3.5 8.4v9.4a2.7 2.7 0 0 0 2.7 2.7h9.4a2.7 2.7 0 0 0 2.7-2.7V14"/>',
 plane:'<path d="M21.9 2.3C21 1.4 19.6 2 17.6 4L14.5 7 4.4 5 2.6 6.8l8 4-5 5.6L2 16l-1 1 3.8 2.2L7 23l1-1-.4-3.6 5.6-5 4 8 1.8-1.8L17 9.5l3-3.1c2-2 2.8-3.2 1.9-4.1Z" fill="currentColor" stroke="none"/>',
 side:'<rect x="2.3" y="4.1" width="19.4" height="15.8" rx="3.2"/><path d="M9 4.8v14.4M5.2 8h1M5.2 11h1M5.2 14h1"/>',
 home:'<rect width="7.5" height="7.5" x="2.6" y="2.6" rx="2.2"/><rect width="7.5" height="7.5" x="13.9" y="2.6" rx="2.2"/><rect width="7.5" height="7.5" x="2.6" y="13.9" rx="2.2"/><rect width="7.5" height="7.5" x="13.9" y="13.9" rx="2.2"/>',
 globe:'<circle cx="12" cy="12" r="9.6"/><ellipse cx="12" cy="12" rx="4.2" ry="9.4"/><path d="M3 9h18M3 15h18"/>',
 stack:'<path d="M2 7.3c-.5-.3-.5-.9 0-1.1l9-4a2.4 2.4 0 0 1 2 0l9 4c.5.2.5.8 0 1.1l-9 4.1c-.8.3-1.2.3-2 0Zm-.1 5 9.2 4.2a2.4 2.4 0 0 0 1.8 0l9.2-4.2M1.9 17.4l9.2 4.2a2.4 2.4 0 0 0 1.8 0l9.2-4.2"/>',
 pulse:'<path d="M1.5 12h4l3-8.3q.35-1 .7 0l5.05 16.5q.35 1 .7 0L18 12h4.5"/>',
 cog:'<path d="M9.6 4.1 10 2h4l.5 2.1 1.7.7 1.8-1.1L20.5 6l-1.1 2.1.6 1.5 2 .5V14l-2 .5-.6 1.6 1 1.8-2.6 2.7-1.8-1.1-1.7.7-.5 2H10l-.6-2-1.7-.7-1.7 1-2.6-2.7 1-1.9-.7-1.6-1.9-.4V10l2-.5.6-1.6-1-1.8L6 3.6l1.9 1.1Z"/><circle cx="12" cy="12" r="3.45"/>',
 sun:'<circle cx="12" cy="12" r="4.8"/><path d="M12 1v2.2m0 17.6V23M1 12h2.2m17.6 0H23M4.2 4.2l1.6 1.6m12.4 12.4 1.6 1.6m0-15.6-1.6 1.6M5.8 18.2l-1.6 1.6"/>',
 moon:'<path d="M20.7 14.2C19.5 18.5 16 21 12 21a9.25 9.25 0 0 1-2.4-18.2c.45-.1.65.2.48.55A8.2 8.2 0 0 0 20 13.6q1.1-.4.7.6Z" fill="currentColor" stroke-width=".45"/>',
 tick:'<path d="m4.8 12.7 4.7 4.6L19.9 6.6" stroke-width="2.6"/>',
 chevron:'<path d="m8.75 5.4 6.5 6.6-6.5 6.6" stroke-width="2.5"/>',
 down:'<path d="m5.5 9 6.5 6.5L18.5 9" stroke-width="2.7"/>',
 back:'<path d="M15.25 5.4 8.75 12l6.5 6.6" stroke-width="2.5"/>',
 close:'<path d="M5.5 5.5 18.5 18.5M5.5 18.5 18.5 5.5" stroke-width="2.1"/>',
 search:'<circle cx="10.2" cy="10.2" r="7.1"/><path d="m15.6 15.6 5.5 5.5" stroke-width="2.4"/>',
 origin:'<path d="M20.3 3.2 3.4 10.5q-1.8.7.2 1.25l7 1.6 1.5 6.95q.5 2.2 1.33.25l7.6-16.4q.6-1.4-.73-.95Z" fill="currentColor" stroke-width="1.15"/>',
 place:'<path d="M19.6 9A7.6 7.6 0 0 0 4.4 9q0 5.2 7.6 13.2Q19.6 14.2 19.6 9ZM14.85 9a2.85 2.85 0 1 0-5.7 0 2.85 2.85 0 0 0 5.7 0Z" fill-rule="evenodd" fill="currentColor" stroke="none"/>',
 aim:'<circle cx="12" cy="12" r="7.9"/><circle cx="12" cy="12" r="3" fill="currentColor" stroke="none"/><path d="M12 1v3M12 20v3M1 12h3M20 12h3"/>',
 download:'<path d="M12 3.7v16.6m-7-7 7 7 7-7" stroke-width="2.4"/>',
 upload:'<path d="M12 20.3V3.7m-7 7 7-7 7 7" stroke-width="2.4"/>',
 gauge:'<path d="M3.2 18.1A10.4 10.4 0 0 1 2 13.5a10 10 0 0 1 20 0q0 2.9-1.3 4.6M12 14l5-5M6 13.4h.8M7.5 9l.6.6m3.9-2v.7M17.5 13.4h.7" stroke-width="2"/><circle cx="12" cy="14" r="1.7" fill="currentColor"/>',
 clock:'<circle cx="12" cy="12" r="9.5"/><path d="M12 6v6l4 2.5"/>',
 star:'<path d="m12 2.5 3.1 6.2 6.8 1-4.85 4.85 1.1 6.75L12 18l-6.15 3.3 1.1-6.75L2.1 9.7l6.8-1Z"/>',
 link:'<path d="m9.8 14.2 4.4-4.4m-6.6.3L5.5 12A4.8 4.8 0 1 0 12 18.7l2-2M9.9 7.5l2.1-2A4.8 4.8 0 0 1 18.7 12l-2 2.1"/>',
 repeat:'<path d="M20.4 8.7A9 9 0 1 0 21 14M21 3v6h-6"/>',
 info:'<circle cx="12" cy="12" r="9.45"/><path d="M12 16.8v-5.6h-1.3M10.5 16.8h3"/><circle cx="12" cy="7.5" r=".6" fill="currentColor"/>',
 paint:'<path d="M12 2.4a9.6 9.6 0 0 0 0 19.2 2.2 2.2 0 0 0 1.9-3.5Q11.8 15 16.5 15H18C24.4 15 22.3 2.4 12 2.4Z"/><g fill="currentColor" stroke="none"><circle cx="7" cy="11" r="1.6"/><circle cx="11" cy="7.2" r="1.6"/><circle cx="16" cy="8.6" r="1.6"/></g>',
 speed:'<path d="M5 8h7m-10 4h9m-6 4h7m3-12 6 8-6 8"/>'
};
function icon(name,sz=20){
 return '<svg xmlns="http://www.w3.org/2000/svg" width="'+sz+'" height="'+sz+'" viewBox="0 0 24 24" class="pm-icon pm-i-'+name+'" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="1.8" aria-hidden="true">'+(glyphs[name]||glyphs.globe)+'</svg>'
}

window.PrismIcon=icon;
})();
