"""ThinkPad P16 Gen 3. Build with Blender 5.2 --background --factory-startup --python build.py -- [draft|final]."""
import bpy, sys, random, math, os
from pathlib import Path
from mathutils import Vector, Matrix
from math import pi,sin,cos,radians
from bpy_extras.object_utils import world_to_camera_view
HERE=Path(__file__).resolve().parent
ROOT=HERE.parent.parent
sys.path.insert(0,str(HERE))
import keys
from png_metadata import remove_metadata
draft='final' not in sys.argv
dest=ROOT/'artifacts/p16studio' if draft else ROOT/'assets/p16'
dest.mkdir(parents=True,exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
sc=bpy.context.scene
sc.unit_settings.system='METRIC'
sc.unit_settings.scale_length=.001
sc.unit_settings.length_unit='MILLIMETERS'
sc.render.engine='CYCLES'
sc.cycles.samples=6 if draft else 32
sc.cycles.use_denoising=True
sc.cycles.max_bounces=5
sc.cycles.transparent_max_bounces=16
sc.cycles.use_adaptive_sampling=True
sc.cycles.adaptive_threshold=.028
sc.render.resolution_x=900 if draft else 2000
sc.render.resolution_y=840 if draft else 1860
sc.render.resolution_percentage=100
sc.render.film_transparent=True
sc.render.image_settings.file_format='PNG'
sc.render.image_settings.color_mode='RGBA'
sc.render.image_settings.color_depth='8'
sc.render.image_settings.compression=60
sc.render.use_persistent_data=True
sc.view_settings.view_transform='AgX'
sc.view_settings.look='AgX - Medium High Contrast'
sc.view_settings.exposure=-.37
prefs=bpy.context.preferences.addons['cycles'].preferences
try:
    prefs.compute_device_type='OPTIX'
    for dev in prefs.get_devices_for_type('OPTIX'):
        dev.use=dev.type=='OPTIX'
        if dev.use: sc.cycles.device='GPU'
except Exception:
    pass
random.seed(1616)
world=bpy.data.worlds.new('Softbox | cool ambient')
sc.world=world
if bpy.app.version<(5,0,0): world.use_nodes=True
world.node_tree.nodes['Background'].inputs['Color'].default_value=(.43,.51,.64,1)
world.node_tree.nodes['Background'].inputs['Strength'].default_value=.50

def group(title):
    global active
    active=bpy.data.collections.new(title)
    sc.collection.children.link(active)
    return active

def srgb(h):
    return tuple((v/12.92 if v<=.04045 else ((v+.055)/1.055)**2.4) for v in [int(h[i:i+2],16)/255 for i in (0,2,4)])+(1,)

def paint(name,hexcode,metal=0.0,rough=.4,light=0):
    mat=bpy.data.materials.new(name)
    c=srgb(hexcode)
    mat.diffuse_color=c
    if bpy.app.version<(5,0,0): mat.use_nodes=True
    p=mat.node_tree.nodes.get('Principled BSDF')
    for key,value in [('Base Color',c),('Metallic',metal),('Roughness',rough),('Emission Color',c),('Emission Strength',light)]:
        p.inputs[key].default_value=value
    return mat

def loc(x,y,z):return Vector((x-181,126-y,z))
def obj(name,data,mat=None):
    o=bpy.data.objects.new(name,data)
    active.objects.link(o)
    if mat: o.data.materials.append(mat)
    return o

def mesh(name,v,f,mat):
    m=bpy.data.meshes.new(name)
    m.from_pydata(v,[],f)
    m.update()
    return obj(name,m,mat)

def edgefinish(o,edge):
    if edge>.001:
        mod=o.modifiers.new('Machine fillet','BEVEL')
        mod.width=edge
        mod.segments=3 if edge>.18 else 2
        mod.limit_method='ANGLE'
        mod.angle_limit=.53
        mod.harden_normals=True
        o.modifiers.new('Planar normals','WEIGHTED_NORMAL')
    return o

def roundxy(w,d,r,n=6):
    r=max(.0001,min(r,w/2-.0001,d/2-.0001))
    return [(sx*(w*.5-r)+r*cos((i+j/n)*pi/2),sy*(d*.5-r)+r*sin((i+j/n)*pi/2))
        for i,(sx,sy) in enumerate(((1,1),(-1,1),(-1,-1),(1,-1))) for j in range(n+1)]

def prism(name,xy,h,mat,edge=0,lower=None):
    n=len(xy)
    lo=lower or xy
    v=[(a,b,-h/2) for a,b in lo]+[(a,b,h/2) for a,b in xy]
    f=[tuple(reversed(range(n))),tuple(range(n,2*n))]+[(i,(i+1)%n,(i+1)%n+n,i+n) for i in range(n)]
    o=mesh(name,v,f,mat)
    for p in list(o.data.polygons)[2:]:p.use_smooth=True
    return edgefinish(o,edge)

def box(name,x,y,z,w,d,h,r,mat,edge=.12):
    o=prism(name,roundxy(w,d,r,6 if r>.55 else 3),h,mat,min(edge,h*.45,d*.4,w*.4))
    o.location=loc(x,y,z)
    return o

def disc(name,x,y,z,r,h,mat):
    n=96 if r>12 else (48 if r>2 else 20)
    o=prism(name,[(r*cos(2*pi*i/n),r*sin(2*pi*i/n)) for i in range(n)],h,mat,min(r*.08,h*.16,.28))
    o.location=loc(x,y,z)
    return o

def text(name,string,x,y,z,height,mat):
    c=bpy.data.curves.new(name,'FONT')
    c.body=string
    c.align_x='CENTER';c.align_y='CENTER'
    c.size=height/.72
    c.resolution_u=5
    o=obj(name,c,mat)
    o.location=loc(x,y,z)
    return o

def line(name,pts,r,mat,smooth=False):
    c=bpy.data.curves.new(name,'CURVE')
    c.dimensions='3D';c.resolution_u=10;c.bevel_depth=r;c.bevel_resolution=3;c.use_fill_caps=True
    s=c.splines.new('BEZIER' if smooth else 'POLY')
    if smooth:
        s.bezier_points.add(len(pts)-1)
        for p,xyz in zip(s.bezier_points,pts):
            p.co=loc(*xyz)
            p.handle_left_type=p.handle_right_type='AUTO'
    else:
        s.points.add(len(pts)-1)
        for p,xyz in zip(s.points,pts):p.co=(*loc(*xyz),1)
    return obj(name,c,mat)

def screw(x,y,z,r=1.55):
    disc('Standoff',x,y,z,r+.38,.34,brass)
    disc('Torx head',x,y,z+.28,r,.42,steel)
    for a in [0,pi/2]:
        box('Screw slot',x,y,z+.50,r*1.38,.33,.035,.14,deep,0).rotation_euler.z=a

shell=paint('Graphite | anodized','343942',.58,.34)
rim=paint('Edge highlights','747D8A',.72,.26)
frame=paint('Carbon composite','262A31',.38,.38)
deep=paint('Port interiors','07090E',.10,.63)
black=paint('Matte black','171A1F',.25,.46)
steel=paint('Satin steel','959EA7',.85,.31)
zinc=paint('Graphite sheets','49505A',.71,.33)
white=paint('Silk print','B0B5BA',.05,.54)
brass=paint('Gold plating','D39443',.82,.32)
red=paint('TrackPoint red','E30D2C',.18,.36,.22)
copper=paint('Blackened copper','865741',.76,.3)
pcb=paint('Multilayer board','172E36',.38,.47)
chip=paint('Silicon','21272D',.29,.44)
wire=paint('Antenna leads','677780',.22,.4)

case=group('01   /   Frame and I-O')
hull=prism('Bevelled undertray',roundxy(361,251,5.4),10.6,shell,1.0,roundxy(349,237,6.3))
hull.location=loc(181,126,6.1)
box('Perimeter joint',181,126,11.4,361.7,251.7,.68,5.5,deep,.20)
def rail(name,w,d,z,h,thick,r,mat):
    p=roundxy(w,d,r)
    q=roundxy(w-thick*2,d-thick*2,r-thick)
    n=len(p)
    v=[(x,y,t) for t,poly in [(z-h/2,p),(z+h/2,p),(z+h/2,q),(z-h/2,q)] for x,y in poly]
    f=[]
    for a in range(4):
        for b in range(n):
            f.append((a*n+b,a*n+(b+1)%n,((a+1)%4)*n+(b+1)%n,((a+1)%4)*n+b))
    edgefinish(mesh(name,v,f,mat),min(.27,h*.32))
rail('Machined upper rail',362,252,14.95,6.64,3.2,5.5,frame)
rail('Chamfer',361.75,251.75,18.26,.37,2.96,5.38,zinc)
rail('Liner',355.73,245.73,14.76,5.94,1.54,2.45,deep)
box('Insulating liner',181,126,11.91,356,246,.27,3,deep,.076)
for s in [-1,1]:
    def side(name,y,z,w,h,r,mat,delta=.04):
        o=box(name,181+s*(181+delta),y,z,h,w,.17,r,mat,.04)
        o.rotation_euler.y=s*pi/2
        return o
    side('Type A stainless shell',30.8,14.83,15.0,6.2,1,rim)
    side('USB-A',30.8,14.83,14.3,5.65,.68,deep,.17)
    side('Type A tongue',30.8,15.78,12.4,1.45,.3,black,.28)
    if s<0:
        side('Thunderbolt 4 rim',125,14.8,10.4,4.4,2.1,steel)
        side('USB-C',125,14.8,9.6,3.7,1.8,deep,.16)
        side('USB-C tongue',125,14.8,7,.54,.23,zinc,.25)
        side('SD Express',156,14.95,27.8,2.9,1.3,deep)
        side('Card slot spring',156,14.98,24,.38,.15,black,.16)
    else:
        side('Security slot',12,14.9,6,2.9,.57,deep)
        side('Combo audio bevel',163,14.9,5.6,5.6,2.79,steel)
        side('3.5 mm audio',163,14.9,4.5,4.5,2.24,deep,.18)
        side('Smart card slot',206,14.6,55,1.23,.6,deep)
    for k in range(28):
        vent=box('Speaker slit',181+s*178.6,183+k*1.26,7.65,2.01,.72,.32,.27,deep,.03)
        vent.rotation_euler.y=s*radians(60)
    for y in (21,226):box('Foot',181+148*s,y,.5,28,5,1.3,2,deep)
    box('Hinge block',181+169.1*s,8,21.5,20.2,12.8,9.2,2,shell,.75)
    box('Hinge seam',181+169.1*s,8,23.62,20.37,13.13,.42,.74,deep)
for pos,num in [(25,17),(275,7)]:
    for i in range(num):
        port=box('Rear exhaust',pos+4.3+i*8.91,.05,13.3,7.5,8.8,.3,.7,deep)
        port.rotation_euler.x=pi/2
        for j in range(3):
            box('Exhaust fin',pos+2.6+j*1.78+i*8.91,-.21,13.3,.35,.3,8,.12,zinc,.03)
for x,w,h in ((192,10,4.4),(210,10,4.4),(232,15.5,5.4),(256,16,10)):
    p=box('Rear connector',x,-.01,14,w,h,.54,.85,deep)
    p.rotation_euler.x=pi/2
    box('Contacts',x,-.36,14,w*.76,.21,.65,.09,zinc,.04)
lid=group('02   /   16 inch display and webcam')
tilt=radians(73)
hinge=loc(181,9,22)
def fold(o):
    o.location=hinge+Matrix.Rotation(tilt,3,'X')@o.location
    o.rotation_euler.x=tilt
    return o
def lidbox(name,x,t,z,w,d,h,r,mat,edge=.1):
    return fold(box(name,x,126-t,z,w,d,h,r,mat,edge))
lidbox('Display housing',181,120,-.6,362,241,5.9,5.45,shell,1.1)
lidbox('Edge band',181,120,2.1,361.2,240.2,.82,4.8,rim,.26)
lidbox('Soft bezel',181,120,2.6,360.45,239.2,.72,4.7,black,.27)
lidbox('Camera lip',181,239.4,.2,99,7.5,5,3.25,frame,.71)
lidbox('Camera face',181,239.25,2.62,99.1,7.12,.62,3.3,black,.18)
lidbox('Privacy shutter rail',181,243.18,.2,16,1.13,1.26,.46,shell,.17)
lidbox('Camera glass',181,237.5,3.01,34,6.7,.41,3.29,deep,.14)
lens=paint('Optics','254565',.52,.14)
for dx,r in [(-11,1.05),(-6,1.45),(0,2.12),(7,1.27),(12,.59),(-25,.64),(25,.64)]:
    fold(disc('IR and RGB sensors',181+dx,126-237.5,3.29,r,.17,shell))
    fold(disc('Lens',181+dx,126-237.5,3.42,r*.72,.12,lens if abs(dx)<=7 else deep))
    if r>1.2:fold(disc('Glint',181+dx-.38,126-238,3.51,.24,.04,steel))
lidbox('OLED gasket',181,124,3.0,348,218.3,.52,1.67,deep,.13)
glass=paint('OLED | midnight reflection','070C12',.38,.25)
nodes=glass.node_tree.nodes
links=glass.node_tree.links
coords=nodes.new('ShaderNodeTexCoord')
slope=nodes.new('ShaderNodeVectorMath');slope.operation='DOT_PRODUCT';slope.inputs[1].default_value=(.45,.55,0)
links.new(coords.outputs['Generated'],slope.inputs[0])
ramp=nodes.new('ShaderNodeValToRGB');ramp.color_ramp.interpolation='EASE'
ramp.color_ramp.elements.remove(ramp.color_ramp.elements[1])
for i,(d,c) in enumerate([(0,'111721'),(.21,'192232'),(.46,'101622'),(.655,'1C2836'),(.674,'243444'),(.86,'475B70'),(1,'293748')]):
    a=ramp.color_ramp.elements.new(d) if i else ramp.color_ramp.elements[0]
    a.position=d
    a.color=srgb(c)
links.new(slope.outputs['Value'],ramp.inputs[0])
p=nodes.get('Principled BSDF')
links.new(ramp.outputs[0],p.inputs['Emission Color'])
p.inputs['Emission Strength'].default_value=.97
p.inputs['Specular IOR Level'].default_value=.13
lidbox('16:10 panel',181,124,3.27,345.2,215.75,.31,1.06,glass,.08)
lidbox('Hinge channel',181,3.3,2.94,318.5,6.1,.22,1.7,shell,.08)
for x in (12,350):
    lidbox('End cap',x,2.85,-.1,19.65,6,5.8,1.6,frame,.41)
    lidbox('Hinge line',x,6.04,2.92,19.3,.62,.21,.22,rim,.05)
fold(text('Model marking','P16',344,126-9.65,3.03,3.25,zinc))
skin=group('03   /   Keyboard and palm rest • exterior view')
box('Deck',181,126,18.7,361.3,251.2,.6,5.2,shell,.29)
keys.build(sys.modules[__name__])
disc('Power switch rim',322,27.5,19.1,6.29,.32,rim)
disc('Power button gasket',322,27.5,19.28,6.05,.24,deep)
disc('Fingerprint sensor',322,27.5,19.53,5.46,.51,frame)
disc('Power LED',313.5,27.5,19.12,.71,.15,paint('White LED','EFF9FF',.09,.38,1.3))
box('Touchpad machining',133.3,204,19.08,116.5,84.4,.24,2.6,zinc,.08)
box('Touchpad surround',133.3,204,19.2,116.1,83.8,.23,2.4,deep,.07)
box('Touchpad 115 x 67',133.3,211.5,19.31,115,67,.37,1.8,black,.14)
for x,w in [(99.82,47.08),(133.3,18.6),(166.78,47.08)]:
    box('TrackPoint button',x,169.9,19.59,w,13.91,.86,1.05,frame,.35)
    if x!=133.3:
        box('Red accent',x,176.1,20,w-.46,.94,.15,.19,red,.05)
    else:
        for t in range(7):disc('Tactile texture',x-5.4+t*1.8,165.1,20.1,.36,.23,rim)
logo=text('Palm rest inlay','ThinkPad',327,222,19.07,6.6,rim)
logo.rotation_euler.z=radians(22)
logo.data.shear=.14
disc('Red dot',320.0,220.77,19.13,.89,.09,red)
text('Audio marking','Dolby Atmos',30,166.3,19.052,2.51,black)

board=group('04   /   Mainboard • keyboard side projection')
box('Logic board',181,98,18.85,349,163,.62,3,pcb,.20)
box('Center bridge',164,19,19.21,122,30,.73,1.4,pcb)
for x,y,w,d in [(137,128,84,101),(229,87,94,102),(51,161,84,29),(241,27,103,31)]:
    box('EMI gasket',x,y,19.8,w+2,d+2,1.05,2,deep)
    box('Graphite shield',x,y,20.56,w,d,1.6,1.3,black,.37)
    box('Thermal foil',x,y,21.4,w-2,d-2,.18,1.35,frame,.08)
    box('Return edge',x-w/2+.94,y,21.57,1.2,d-3,.16,.4,zinc,.04)
    for a in [-1,1]:
        for b in [-1,1]:screw(x+a*(w/2-3.1),y+b*(d/2-3.1),21.45,1.05)
for i in range(24):
    box('Board trace',200+i*2,157,19.26,.24,38,.06,.072,zinc,0)
for xo,yo,w,d in [(185,146,143,29),(58,107,34,36),(279,112,62,32),(150,8,52,28),(82,68,10,33),(274,75,9,33)]:
    for i in range(int(w//11)):
        for j in range(int(d//9)):
            x=xo+5+i*11
            y=yo+4+j*9
            box('Power IC',x,y,19.97,random.uniform(4,7.2),random.uniform(3.4,6.1),1.27,.55,random.choice([chip,zinc,black]),.17)
            for t in [-2,0,2]:
                box('SMD capacitor',x+4.7,y+t,19.64,1.3,.72,.56,.17,random.choice([steel,brass,white]),.09)
for i in range(2):
    box('Inductor shield',224+i*11,160,21,9.2,11,2.84,.5,zinc,.29)
    text('Value','1R0',224+i*11,160,22.46,1.84,white)
box('WLAN bracket',75,132,20.1,25.9,26,1.8,1.35,steel,.29)
box('Wi-Fi module',75,132,21.17,22.2,24,.44,.59,pcb)
box('RF shield',74,134,21.5,17.5,17,.51,.85,white)
for x0,y0,w,d in [(74,133,13,7),(137,104,38,6),(137,122,48,9),(31,160,19,5)]:
    box('Module label',x0,y0,21.86,w,d,.15,.24,white,.045)
    for j in range(int(w/1.15)):
        box('Label line',x0-w/2+1+j*1.12,y0-.2,21.96,random.uniform(.19,.83),d-1.7,.044,.05,deep,.009)
for i in range(2):
    line('Antenna lead',[(68+i*12,122,22),(67+i*11,116,22),(45,111-i*1.3,22),(21-i*2,99,22),(7+i*2,69,21),(11+i*1.6,18,21)],.51,wire if i else black,True)
    disc('RF connector',68+i*12,122,22.1,1.4,.97,brass)
for x in (8,354):
    for y in (16,122,173,237):screw(x,y,19.9,1.83)
for x in [52,183,228,292,324]:screw(x,144,20.04,1.74)
for i in range(3):
    line('Harness',[(14,240-i,19.3),(120,239-i,19.5),(179,244-i,19.3),(282,239-i,19.3),(345,238-i,19.3)],.68,[black,wire,brass][i],True)
for x in (14,348):
    box('Speaker body',x,207,20.73,12.94,54,3.76,3.97,black,.45)
    box('Acoustic rim',x,207,22.6,9.8,43,.84,4.3,zinc,.11)
    box('Acoustic membrane',x,207,23,8.48,40.8,.47,4.1,deep,.12)
    for j in range(11):box('Grille',x,193+j*2.85,23.34,7.5,.63,.23,.21,frame,.05)
    line('Speaker panel',[(x,234,20),(x,244,20),(x+(94 if x<181 else -94),244,20)],1,brass)
    screw(x,235,22)
for x in [59,87,273,302]:
    box('Carrier tab',x,239,19.54,13,12.7,1.1,1.7,zinc)
    screw(x,239,20.62)

# The memory cover, SSD foil, retention clips, power stages and board edge traces.
for x,y in [(136,141),(48,161),(221,125)]:
    for j in range(4):
        box('Folded lip',x-13+j*8.6,y,21.73,5.9,.62,.28,.16,zinc,.045)
for a in (-1,1):
    for y in (92,132,157):
        box('Cover spring',137+a*40.6,y,21.77,1.9,7,.56,.52,steel)
    for i in range(8):
        box('Thermal press',231+i*4,85+a*12,21.61,2.1,2.1,.23,.29,black,.069)
    box('Heatsink fold',234,93+a*33,21.66,75,.84,.37,.16,zinc)
for i in range(14):
    y=108+i*2.2
    box('Module EMI edge',48.8,y,19.73,9,.74,.27,.23,brass if i%4==2 else zinc,.05)
for x,y in [(76,162),(116,72),(241,131),(117,165),(265,80)]:
    screw(x,y,21.93,1.76)
for j in range(5):
    for i in range(9):
        box('Array',18+i*2.65,123+j*2.76,19.8,1.39,.82,.79,.18,random.choice([black,zinc,steel]))
for x in [26,102,181,288,328]:
    for n in range(3):
        line('PCB routing',[(x+n*1.23,150,19.28),(x+n*1.23,162,19.28),(x+6+n*1.23,168,19.28),(x+6+n*1.23,178,19.28)],.14,brass if n==2 else wire)
for y in [87,104,121,138,155]:
    for x in (6,357):
        box('Ground tab',x,y,20.1,3.9,7.8,.66,.5,steel)
        screw(x,y,20.56,1.15)
for k in range(6):
    box('Memory shield fold',154,152+k*2.86,21.76,28,.54,.27,.2,zinc,.06)
box('SSD label',59,163,21.65,22,6,.19,.66,chip,.05)
text('SSD marking','M.2',59,163,21.8,2.51,white)
for k in [-1,1]:
    line('Thermal contact',[(208,84+k*14,21.97),(213,79+k*14,21.97),(247,79+k*14,21.97),(252,84+k*14,21.97)],.52,zinc)
for i in range(18):
    box('Controller socket',233+i*2.2,40.86,21.59,.71,5.7,.39,.3,brass,.03)
cool=group('05   /   Vapour chamber and twin blowers')
for x,y,mirror in [(45.8,70.8,-1),(315.5,74.6,1)]:
    box('Fin housing',x,29,20.9,64,45,3.55,4,black,.81)
    box('Blower outlet',x,47,20.9,67.6,48,3.55,5,frame,.61)
    box('Fin array',x,15,22.87,62,16,.52,1,deep)
    for j in range(39):
        box('Graphite fin',x-29.5+j*1.55,15,23.32,.69,15,1,.2,zinc)
    for radius,h,z,m in [(35.5,3.3,20.91,black),(34.7,1.8,22.5,zinc),(33.7,1,23.1,black),(31.8,.7,23.2,rim),(31.2,.81,23.33,deep)]:
        disc('Blower shroud',x,y,z,radius,h,m)
    for radius,h,z,m in [(15.25,2.1,24,black),(14.55,1.31,24.9,zinc),(14,.98,25.28,frame),(10.75,.28,25.77,black),(3,.25,25.94,zinc),(1.85,.26,26,steel)]:
        disc('Fan hub',x,y,z,radius,h,m)
    for i in range(57):
        a=i*2*pi/57
        v=[]
        for j in range(10):
            f=j/9
            rad=14.7+f*15.75
            theta=a+mirror*(.5*f-.18*f*f)
            for offset,z in [(0,23.58),(.025,25.07),(.04,25.18)]:
                v.append((rad*cos(theta+mirror*offset),rad*sin(theta+mirror*offset),z))
        blade=mesh('Curved impeller',v,[(j,j+1,j+4,j+3) for j in range(27) if j%3<2],zinc)
        blade.location=loc(x,y,0)
        for p in blade.data.polygons:p.use_smooth=True
        s=blade.modifiers.new('Blade gauge','SOLIDIFY');s.thickness=.21
    for theta in (42,135,230,315):
        a=radians(theta)
        screw(x+36*cos(a),y+36*sin(a),22.96,1.6)
for n in [0,1]:
    q=15*n
    pts=[(53,26+q),(77,26+q),(89,28+q),(108,46+q),(119,49+q),(242,49+q),(254,46+q),(275,28+q),(285,26+q),(308,26+q)]
    for dz,w,m in [(22.4,7.2,black),(23.6,6.4,shell),(24.32,5.67,zinc)]:
        p=line('Flattened heat pipe',[(x,y,0) for x,y in pts],w,m,True)
        p.scale.z=.16
        p.location.z=dz
    line('Heat pipe seam',[(x,y+4.5,25.05) for x,y in pts],.27,rim,True)
for x in [47,313]:
    box('Manifold',x,32.6,24.31,28,30,2.25,2.42,frame,.46)
    for t in (0,1):screw(x-10+20*t,24.5,25.55,1.06)

battery=group('06   /   Battery pack • one state of charge')
box('Pack retention cradle',181.5,207.56,20.5,322,54.5,3.7,3.5,black,.54)
box('Foam gasket',181.5,207.36,22.45,319.3,50,.75,2.2,zinc,.27)
box('Battery casing',181.5,207.36,23.24,317.5,49.3,1.7,2,deep,.42)
emerald=paint('Pack charge • emissive laminate','03AF56',.25,.29,.26)
trim=paint('Pack charge • luminous bead','60FFAE',.2,.24,1.3)
emboss=paint('Pack charge • silkscreen','D0FFE0',.15,.44,.24)
tint=paint('Pack charge • score','0B8C4B',.26,.31,.20)
box('Foil reveal',181.5,207.36,24.12,315,47,.51,1.79,trim,.16)
box('Battery pack',181.5,207.36,24.79,313.3,45.5,1.47,1.62,emerald,.62)
for i in range(1,4):
    x=25+313*i/4
    box('Foil crease',x,207.36,25.53,.92,43,.039,.4,tint,.01)
    box('Foil glint',x+.46,207.36,25.56,.32,42.4,.047,.15,trim,.01)
for i in range(5):
    x=36+i*72.5
    box('Retention clip',x,232.52,23.12,8.8,3.2,1.8,.97,black,.29)
    box('Nickel flange',x,233.15,24.07,6.12,1.9,.32,.49,steel)
text('Pack label','BATTERY',61,204.2,25.59,6.3,emboss)
text('Chemistry','LITHIUM  ION',61,214.3,25.58,2.49,emboss)
for i in range(8):
    box('Laminate relief',309.7+i*2.64,208.34,25.56,.95,17,.075,.3,tint,.02)
for x in [30,333]:
    for y in [181.46,233.53]:screw(x,y,23.39,1.24)
box('Battery header',209,180,21.03,26,7.03,3.66,1,deep,.48)
for k in range(10):
    x=198.4+2.37*k
    line('Pack leads',[(x,183,22),(x,178,24),(x+9,171,23),(x+9,167,22)],.98,black if k<6 else red if k<8 else wire,True)
box('Harness latch',218,166,22,26,5.2,2.44,.68,black)

studio=group('07   /   Studio rig')
def light(label,where,aim,lum,w,h,rgb):
    d=bpy.data.lights.new(label,'AREA')
    d.shape='RECTANGLE';d.size=w;d.size_y=h;d.energy=lum*1000000
    d.color=rgb
    o=obj(label,d)
    o.location=Vector(where)
    o.rotation_euler=(Vector(aim)-o.location).to_track_quat('-Z','Y').to_euler()
    return o
light('Key silk',(-330,-275,490),(0,0,0),3.5,390,210,(.91,.96,1))
light('Right wing',(355,10,201),(0,20,65),2.4,60,330,(.68,.83,1))
light('Front fill',(155,-465,157),(0,-75,5),1.7,460,191,(1,.89,.79))
light('Port strip',(-350,90,104),(0,-70,17),1.28,45,245,(.75,.87,1))
light('Lid kicker',(-159,305,360),(0,25,84),5,538,41,(.58,.76,1))
light('Bar overhead',(-65,-90,605),(10,10,60),1.05,410,49,(.89,.93,1))
cam=obj('P16 • cutaway',bpy.data.cameras.new('100 mm studio'))
sc.camera=cam
cam.data.type='PERSP'
cam.data.clip_end=5200
cam.data.clip_start=1
cam.data.lens=82
target=Vector((0,10,87))
cam.location=target+Vector((-508,-959,921))
cam.rotation_euler=(target-cam.location).to_track_quat('-Z','Y').to_euler()
bpy.context.view_layer.update()
def proj(v):
    p=world_to_camera_view(sc,cam,v)
    return p.x,1-p.y
corners=[loc(x,y,z) for x in [0,362] for y in [0,252] for z in [1,20]]
corners.extend(hinge+Matrix.Rotation(tilt,3,'X')@Vector((x,y,z)) for x in [-181,181] for y in [0,242] for z in [-3,3.5])
def fit():
    pts=[proj(v) for v in corners]
    xx,yy=zip(*pts)
    return (min(xx)+max(xx)-1)/2,(min(yy)+max(yy)-1)/2,max(max(xx)-min(xx),max(yy)-min(yy))
for i in range(3):
    dx,dy,extent=fit()
    cam.data.shift_x+=dx
    cam.data.shift_y-=dy*sc.render.resolution_y/sc.render.resolution_x
    cam.data.lens*=.954/extent
    bpy.context.view_layer.update()
print('Framing',fit(),flush=True)
print('Pack screen projection',*[proj(loc(x,y,18.96)) for y in [184,230] for x in [24,181.5,339]],flush=True)
# Recess internals beneath the magnesium rail. Keep the X-ray registration of
# the underside components, with their inspection faces oriented to the viewer.
for col in [board,cool,battery]:
    for o in col.objects:o.location.z-=6.63
ghost=group('08   /   X-ray • etched details')
ghostmat=paint('Ghost key','8DA8B9',.51,.28,.10)
nodes=ghostmat.node_tree.nodes
tr=nodes.new('ShaderNodeBsdfTransparent')
mix=nodes.new('ShaderNodeMixShader')
mix.inputs[0].default_value=.43
for a,b in [(tr.outputs[0],mix.inputs[1]),(nodes.get('Principled BSDF').outputs[0],mix.inputs[2]),(mix.outputs[0],nodes.get('Material Output').inputs[0])]:
    ghostmat.node_tree.links.new(a,b)
def arc_outline(name,x,y,z,w,d,r,thick,mat):
    pts=[(x+a,y-b,z) for a,b in roundxy(w,d,r)]
    return line(name,pts+[pts[0]],thick,mat)
for o in list(skin.objects):
    if o.name.startswith(('Row ','Cursor |','Function |','Utility |','Numeric |')) and o.type=='MESH' and 'skirt' not in o.name and 'bar' not in o.name and 'indicator' not in o.name:
        xx=[v.co.x for v in o.data.vertices];yy=[v.co.y for v in o.data.vertices]
        arc_outline('Etched key',181+o.location.x,126-o.location.y,20.17,max(xx)-min(xx),max(yy)-min(yy),1.7,.165,ghostmat)
    if o.name.startswith(('TrackPoint ','Power switch','Power button','Fingerprint','Power LED','Red accent')):
        cp=o.copy();ghost.objects.link(cp)
arc_outline('Touch surface',133.3,211.5,19.86,115,67,1.8,.225,ghostmat)
arc_outline('Pad contour',133.3,204,19.85,116.5,84.4,2.6,.19,ghostmat)
arc_outline('Keyboard outline',181,98.5,20.2,348,113,2,.27,ghostmat)
arc_outline('Trim',181,126,19.21,360,250,5,.43,rim)
def visible(col,value):
    col.hide_render=not value
    col.hide_viewport=not value
def mode(outer=False,empty=False):
    visible(skin,outer)
    visible(ghost,not outer and 'bare' not in sys.argv)
    for col in [board,cool,battery]:visible(col,not outer)
    if empty:
        for mat,h in zip((emerald,trim,emboss,tint),('303B43','7E929D','9AABB3','1D242B')):
            p=mat.node_tree.nodes.get('Principled BSDF')
            p.inputs['Base Color'].default_value=srgb(h)
            p.inputs['Emission Strength'].default_value=0
def render(name):
    sc.render.filepath=str(dest/(name+'.png'))
    bpy.ops.render.render(write_still=True)
    remove_metadata(Path(sc.render.filepath))
def save():
    sc.render.filepath='//../../assets/p16/Cutaway.png'
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type=='VIEW_3D':
                area.spaces.active.region_3d.view_perspective='CAMERA'
                area.spaces.active.region_3d.view_camera_zoom=10
                area.spaces.active.overlay.show_overlays=False
                area.spaces.active.shading.color_type='MATERIAL'
    sc['About']='ThinkPad P16 Gen 3 / Battery Status / Derrick Yao. Toggle collection 03 against 04–06 and 08 for the exterior view. Dimensions in mm.'
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str((dest if draft else HERE)/'P16-Gen3.blend'),compress=True)
top=obj('P16 • internal plan',bpy.data.cameras.new('Ortho / 378 mm'))
top.data.type='ORTHO'
top.data.ortho_scale=378
top.data.clip_end=2000
top.location=(0,0,628)
top.rotation_euler=(0,0,0)
mode()
save()
render('Cutaway')
mode(True)
render('Exterior')
mode(False,True)
# Only the pack changes between full and idle. Crop to its registered region.
sc.render.use_border=True;sc.render.use_crop_to_border=True
sc.render.border_min_x=.25;sc.render.border_max_x=.95
sc.render.border_min_y=.05;sc.render.border_max_y=.40
render('Standby')
sc.render.use_border=False;sc.render.use_crop_to_border=False
visible(ghost,False)
visible(lid,False)
sc.camera=top
sc.render.resolution_y=644 if draft else 1430
render('Internal')
print('Studio complete',flush=True)
