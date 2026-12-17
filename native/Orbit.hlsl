// Battery Status / P16 Gen 3. World space is right handed in millimetres.
cbuffer Scene : register(b0) {
    float4 axisR;
    float4 axisU;
    float4 eye;
    float4 lens;      // projection x,y; center shift x,y
    float4 charge;    // x limit, low, top-view mode, charge known
};

struct Pixel {
    float4 pos : SV_Position;
    float3 world : POSITION;
    float3 normal : NORMAL;
    float3 color : COLOR;
    nointerpolation uint kind : BLENDINDICES;
};

Pixel VS(float3 p:POSITION,float3 n:NORMAL,float4 rgba:COLOR) {
    Pixel o;
    float3 v=p-float3(0,axisR.w,axisU.w);
    float z=eye.w-dot(eye.xyz,v);
    float w=charge.z>0.5 ? eye.w : z;
    float2 q=float2(dot(axisR.xyz,v),dot(axisU.xyz,v));
    // Keep depth precision across sub-millimetre gaps in the keyboard and board.
    float depth=charge.z>0.5 ? (z-900.0)/1100.0 : (2000.0/1100.0)*(z-900.0)/z;
    o.pos=float4(q*lens.xy+lens.zw*w,depth*w,w);
    o.world=p; o.normal=n; o.color=rgba.rgb;
    o.kind=uint(round(rgba.a*255.0));
    return o;
}
float4 PS(Pixel i) : SV_Target {
    float3 n=normalize(i.normal);
    float3 v=normalize(eye.xyz*eye.w+float3(0,axisR.w,axisU.w)-i.world);
    if(dot(n,v)<0) n=-n;
    float3 color=i.color;
    float3 key=normalize(float3(-.48,-.62,.79));
    float3 fill=normalize(float3(.83,.1,.6));
    float k=saturate(dot(n,key));
    float f=saturate(dot(n,fill));
    float fres=pow(1.0-saturate(dot(v,n)),3.0);
    float3 lighting=float3(.65,.72,.79)+k*.43+f*float3(.16,.23,.28);
    float3 h=reflect(-v,n);
    float studio=pow(saturate(dot(h,key)),18)*.18+pow(saturate(dot(h,fill)),12)*.25;
    float strip=pow(saturate(1-abs(h.z-.39)),28)*.21;
    float3 c=color*lighting+(studio+strip+fres*.17)*float3(.80,.89,1)*(i.kind==9 ? 1.17 : .49);
    if(i.kind>=1 && i.kind<=4) {
        bool live=charge.w>.5 && i.world.x<=charge.x && charge.z<.5;
        float3 ink=live ? (charge.y>.5 ? float3(.97,.52,.045) : float3(.20,.76,.43)) : float3(.22,.29,.36);
        c=ink*(.69+.16*k+.14*f+.075*cos(i.world.x*.014)) + .055*studio;
        if(i.kind==2) c+=.21;
        if(i.kind==3) c=live ? float3(.91,.99,.93) : float3(.65,.73,.8);
        if(i.kind==4) c*=.78;
    } else if(i.kind==5) {
        float a=i.world.x/345+.5, b=saturate((i.world.z-28)/206);
        float shade=a*.45+b*.55;
        c=lerp(float3(.043,.068,.096),float3(.18,.25,.32),smoothstep(.25,1,shade));
        c+=float3(.035,.045,.064)*smoothstep(.63,.65,shade);
        c+=.043*studio+fres*.08;
    } else if(i.kind==6) {
        return float4(.52,.69,.77,.45);
    } else if(i.kind==7 || i.kind==8) {
        c=color*(.84+.19*k)+fres*.10;
    }
    return float4(saturate(c),1);
}
