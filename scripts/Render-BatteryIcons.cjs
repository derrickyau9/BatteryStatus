// Regenerate the Windows source and indexed, transparent PNG frames from the SVGs.
// Build-time only. No web engine, fonts, or Node dependencies in the application.
const fs = require('node:fs');
const path = require('node:path');
const { Resvg } = require('@resvg/resvg-js');
const root = path.resolve(__dirname, '..');
const read = name => fs.readFileSync(path.join(root, 'design/icon', name + '.svg'), 'utf8');
const font = path.join(process.env.SystemRoot, 'Fonts', 'segoeuib.ttf');
const live = read('BatteryStatusLive');
const output = path.join(root, 'artifacts/candidate/svgtools');
fs.mkdirSync(output, {recursive:true});
const draw = (svg, size) => new Resvg(svg, {
    font:{loadSystemFonts:false, fontFiles:[font], defaultFontFamily:'Segoe UI'},
    fitTo:{mode:'width', value:size}
}).render().asPng();

function frame(p, ac, small) {
    const value = p < 0 ? '–' : String(p);
    const size = p === 100 ? 91 : 113;
    const x = p < 10 ? 170 : p === 100 ? 207 : 195;
    let svg = live.replace('width="112.5"', 'width="' + Math.max(0, 1.5*p) + '"')
        .replace('>75<', '>' + value + '<')
        .replace('x="101" y="111" font-size="113"', 'x="'+(p<0?128:101)+'" y="'+(p===100?106:111)+'" font-size="'+size+'"')
        .replace('x="195" y="110" font-size="64"', 'x="'+x+'" y="'+(p===100?105:110)+'" font-size="'+(p===100?56:64)+'"');
    if (p < 0) svg = svg.replace(/<text id="unit"[^<]+<\/text>/, '');
    if (!ac) svg = svg.replace(/<path id="ac"[^>]+\/>/, '');
    if (small) {
        // No tiny percent sign. Spend those pixels on the actual digits.
        svg = svg.replace(/<g id="percent"[\s\S]*?<\/g>/,
            '<text x="127" y="135" text-anchor="middle" font-family="Segoe UI" font-weight="700" font-size="'+
            (p===100?140:170)+'" letter-spacing="-5" fill="white">'+value+'</text>')
            .replace('<g id="battery">','<g id="battery" transform="translate(-10 24) scale(1.08 .94)">');
    }
    return svg;
}

// Directory then PNG bytes. Frame 0 is unavailable, 1–101 DC, 102–202 AC.
// Each frame has two entries, large first. Decode only the current pair.
const images = [];
for (let i = 0; i < 203; ++i) {
    const p = (i-1)%101;
    for (const small of [false,true]) {
        const svg = frame(p, i>=102, small);
        images.push(draw(svg, small ? 48 : 96));
        if ([0,1,8,26,51,76,100,101,102,127,152,177,201,202].includes(i)) {
            for (const size of (small?[16,24,32]:[36,54,128]))
                fs.writeFileSync(path.join(output,'frame-'+i+'-'+size+'.png'),draw(svg,size));
        }
    }
}
const table = Buffer.alloc(4*(images.length+1));
let position=table.length;
images.forEach((image,index)=>{
    table.writeUInt32LE(position,4*index);
    position+=image.length;
});
table.writeUInt32LE(position,4*images.length);
fs.writeFileSync(path.join(root,'assets/BatteryStatus.frames'),Buffer.concat([table,...images]));
fs.writeFileSync(path.join(output,'static.png'),draw(read('BatteryStatus'),1024));
console.log('Rendered '+images.length+' frames ('+position+' bytes).');

// Rasterize at build time so the desktop widget can reuse GDI+ bitmaps.
const symbols = path.join(root, 'assets', 'symbols');
for (const key of ['Bolt','Battery','Apps','Settings','Clock','Average','Over','Rated']) {
    const svg = fs.readFileSync(path.join(symbols, key + '.svg'));
    const png = new Resvg(svg, {
        font: {loadSystemFonts:false},
        fitTo: {mode:'zoom',value:4}
    }).render().asPng();
    fs.writeFileSync(path.join(symbols, key + '.png'), png);
}
