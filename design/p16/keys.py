def build(b):
    """ANSI P16 Gen 3 keyboard, in mm from the rear left corner of the deck."""
    bed = b.paint("Keyboard | recessed bed", "090B0F", 0.12, 0.57)
    skirt = b.paint("Keyboard | lower shell", "15181D", 0.04, 0.37)
    face = b.paint("Keyboard | graphite PBT", "25282D", 0.06, 0.43)
    edge = b.paint("Keyboard | lip", "3A3E44", 0.17, 0.35)
    ink = b.paint("Keyboard | legends", "DFE2E6", 0.0, 0.54)
    small = b.paint("Keyboard | function legends", "B4BBC4", 0.0, 0.5)
    red = b.paint("TrackPoint | rubber", "DE102C", 0.0, 0.68)
    rub = b.paint("TrackPoint | grip", "FB3047", 0.0, 0.76)

    # 15 standard units and the slightly narrower four-column numeric bank.
    x0, pitch, num_x, npitch = 9.1, 18.4, 286.9, 16.5
    y0, step = 56.25, 19.35
    b.box("Keyboard recess lip", 181, 98.5, 19.028, 348, 113, .105, 2.0, edge, edge=.032)
    b.box("Keyboard recess", 181, 98.5, 19.07, 346.7, 111.9, .12, 1.5, bed, edge=.035)
    b.box("Cursor cluster recess", x0+13.5*pitch, 155.8, 19.045,
          3*pitch+1.3, 8.2, .13, 1.4, bed, edge=.04)

    def key(bank, x, y, w, d, label="", secondary="", size=2.55, inset=False):
        name = bank + " | " + (label or "Space")
        radius = 1.15 if d < 13 else 2.0
        b.box(name+" skirt", x, y, 19.39, w+.46, d+.45, .53, radius+.18, skirt, edge=.16)
        b.box(name, x, y, 19.9, w, d, .76, radius, face, edge=.31)
        if label and label != "Windows":
            px = x - w*.21 if inset and len(label)==1 else x
            py = y - d*.16 if secondary else y - d*.13 if inset else y
            b.text(name+" legend", label, px, py, 20.303, size, ink)
        if secondary:
            b.text(name+" alt", secondary, x, y+d*.188, 20.305, 1.55, small)
        if label=="Windows":
            for dx in (-1.04, 1.04):
                for dy in (-1.04, 1.04):
                    b.box("Super mark", x+dx, y+dy, 20.31, 1.84, 1.84, .04, .06, ink, edge=.012)
        if label in ("F", "J") or (bank=="Numeric" and label=="5"):
            b.box(name+" tactile bar", x, y+d*.35, 20.345, 4.2, .53, .15, .24, edge, edge=.05)
        if label in ("Caps", "Esc", "Num") or (bank=="Function" and label in ("F1","F4")):
            b.disc(name+" indicator", x+w*.36, y-d*.28, 20.323, .46, .07, small)

    # Escape, three banks of four and four navigation keys.
    fn = ["Esc"] + ["F"+str(i) for i in range(1,13)] + ["Home", "End", "Ins", "Del"]
    fn_alt = ["FnLock","Mute","Vol -","Vol +","Mic","Sun -","Sun +",
              "LCD","Mode","PrtSc","Call","End","*"]
    unit = (15*pitch-4*2.05)/17.25
    xx = x0
    for i, label in enumerate(fn):
        if i in (1,5,9,13):
            xx += 2.05
        width = unit*(1.25 if i==0 else 1)
        key("Function", xx+width/2, 49.48, width-1.75, 10.18, label,
            fn_alt[i] if i<len(fn_alt) else "", 2.04)
        xx += width
    for i, label in enumerate(("Calc","(",")","<-")):
        key("Utility", num_x+(i+.5)*npitch, 49.48, npitch-1.8, 10.18, label, size=2.05)

    # Each tuple gives keycap width in units, primary legend and optional shifted legend.
    rows = [
        [(1,c,s) for c,s in zip(chr(96)+"1234567890-=", '~!@#$%^&*()_+')] + [(2,"Backspace")],
        [(1.5,"Tab")] + [(1,c) for c in "QWERTYUIOP"] + [(1,"[","{"),(1,"]","}"),(1.5,"\\","|")],
        [(1.75,"Caps")] + [(1,c) for c in "ASDFGHJKL"] + [(1,";",":"),(1,"'",'"'),(2.25,"Enter")],
        [(2.25,"Shift")] + [(1,c) for c in "ZXCVBNM"] + [(1,",","<"),(1,".",">"),(1,"/","?"),(2.75,"Shift")],
        [(1.25,"Ctrl"),(1,"Fn"),(1,"Windows"),(1,"Alt"),(4.5,""),(1,"Alt"),(1,"Menu"),(1.25,"Ctrl")],
    ]
    for row, layout in enumerate(rows):
        col = 0
        for units, label, *alt in layout:
            x, y = x0+(col+units/2)*pitch, y0+(row+.5)*step
            key("Row "+str(row+1), x, y, units*pitch-2.06, step-2.22, label,
                alt[0] if alt else "", 2.64 if len(label)==1 else 2.14, inset=True)
            col += units
        assert abs(col-(12 if row==4 else 15))<.001

    for row, names in enumerate((("PgUp","^","PgDn"),("<","v",">"))):
        for col, label in enumerate(names):
            key("Cursor", x0+(12.5+col)*pitch, 139.56+row*13.15,
                pitch-1.98, 11.12, label, size=2.6 if len(label)==1 else 1.95)

    for row, labels in enumerate((("Num", "/", "*", "-"),("7","8","9","+"),
                                  ("4","5","6"),("1","2","3","Enter"),("0",None,"."))):
        for col, label in enumerate(labels):
            if label is None:
                continue
            w, d = (2 if label=="0" else 1), (2 if label in ("+","Enter") else 1)
            key("Numeric", num_x+(col+w/2)*npitch, y0+(row+d/2)*step,
                npitch*w-1.9, step*d-2.22, label, size=2.55 if len(label)==1 else 1.95)

    # Red grip cap at the G/H/B junction, concentric boot and staggered stippling.
    tx, ty = x0+6.75*pitch, y0+3*step
    b.disc("TrackPoint boot", tx, ty, 20.27, 4.48, .17, bed)
    b.disc("TrackPoint stem", tx, ty, 20.51, 3.65, .47, red)
    b.disc("TrackPoint rim", tx, ty, 20.86, 4.0, .35, red)
    b.disc("TrackPoint crown", tx, ty, 21.075, 3.77, .15, red)
    for j in range(-4,5):
        for i in range(-4,5):
            dx, dy = (i+.5*(j%2))*.79, j*.685
            if dx*dx+dy*dy < 3.47**2:
                b.disc("TrackPoint grip", tx+dx, ty+dy, 21.198, .194, .116, rub)
