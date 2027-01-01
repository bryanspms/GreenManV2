using System;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace GreenMan.Desktop.Rendering;

// Original procedural signed-distance geometry; no third-party mesh or morph targets.
internal sealed class PlasmaHeadRenderer
{
    private const int ArrayBuffer = 0x8892, StaticDraw = 0x88E4, Float = 0x1406;
    private const int VertexShader = 0x8B31, FragmentShader = 0x8B30;
    private const int Framebuffer = 0x8D40, ColorBufferBit = 0x4000, Triangles = 4;
    private int _program, _buffer, _vao;
    private readonly bool _hasVao;
    private int _width, _height, _time, _state, _jaw, _funnel, _energy, _quality, _idle, _waitingForOutput, _gaze, _glance, _leftBrow, _rightBrow, _camera, _zoom;

    public PlasmaHeadRenderer(GlInterface gl)
    {
        var version = gl.ContextInfo.Version;
        var es = version.Type == GlProfileType.OpenGLES;
        var modern = !es && version.Major >= 3 && !version.IsCompatibilityProfile;
        _hasVao = version.Major >= 3;
        var prefix = es ? "#version 100\nprecision highp float;\n" : modern ? "#version 150\n" : "#version 120\n";
        var vertex = prefix + (modern ? "in vec2 position;\n" : "attribute vec2 position;\n") +
            "void main() { gl_Position = vec4(position, 0.0, 1.0); }";
        var fragment = prefix + (modern ? "out vec4 outColor;\n#define OUTPUT outColor\n" : "#define OUTPUT gl_FragColor\n") + Fragment;
        int vs = 0, fs = 0;
        try
        {
            vs = Compile(gl, VertexShader, vertex);
            fs = Compile(gl, FragmentShader, fragment);
            _program = gl.CreateProgram();
            if (_program == 0) throw new InvalidOperationException("Could not create shader program.");
            gl.AttachShader(_program, vs);
            gl.AttachShader(_program, fs);
            gl.BindAttribLocationString(_program, 0, "position");
            var error = gl.LinkProgramAndGetError(_program);
            if (error is not null) throw new InvalidOperationException("Shader link: " + error);
            if (_hasVao)
            {
                _vao = gl.GenVertexArray();
                if (_vao == 0) throw new InvalidOperationException("Could not create vertex array.");
                gl.BindVertexArray(_vao);
            }
            _buffer = gl.GenBuffer();
            if (_buffer == 0) throw new InvalidOperationException("Could not create vertex buffer.");
            gl.BindBuffer(ArrayBuffer, _buffer);
            var vertices = new float[] { -1, -1, 3, -1, -1, 3 };
            var handle = GCHandle.Alloc(vertices, GCHandleType.Pinned);
            try { gl.BufferData(ArrayBuffer, (IntPtr)(vertices.Length * sizeof(float)), handle.AddrOfPinnedObject(), StaticDraw); }
            finally { handle.Free(); }
            gl.EnableVertexAttribArray(0);
            gl.VertexAttribPointer(0, 2, Float, 0, 0, IntPtr.Zero);
            _width = Uniform(gl, "width"); _height = Uniform(gl, "height");
            _time = Uniform(gl, "time"); _state = Uniform(gl, "state");
            _jaw = Uniform(gl, "jaw"); _funnel = Uniform(gl, "funnel");
            _energy = Uniform(gl, "energy"); _quality = Uniform(gl, "quality");
            _idle = Uniform(gl, "idle");
            _waitingForOutput = Uniform(gl, "waitingForOutput");
            _gaze = Uniform(gl, "gaze");
            _glance = Uniform(gl, "glance");
            _leftBrow = Uniform(gl, "leftBrow");
            _rightBrow = Uniform(gl, "rightBrow");
            _camera = Uniform(gl, "cameraOn");
            _zoom = Uniform(gl, "zoom");
        }
        catch { Dispose(gl); throw; }
        finally { if (vs != 0) gl.DeleteShader(vs); if (fs != 0) gl.DeleteShader(fs); }
    }

    private static int Compile(GlInterface gl, int kind, string source)
    {
        var shader = gl.CreateShader(kind);
        if (shader == 0) throw new InvalidOperationException("Could not create shader.");
        var error = gl.CompileShaderAndGetError(shader, source);
        if (error is null) return shader;
        gl.DeleteShader(shader);
        throw new InvalidOperationException("Shader compilation: " + error);
    }

    private int Uniform(GlInterface gl, string name) => gl.GetUniformLocationString(_program, name);

    public void Render(GlInterface gl, int framebuffer, int width, int height, float time, float state,
        float jaw, float funnel, float energy, float idle, bool lowQuality, bool waitingForOutput, float gaze, float glance, float leftBrow, float rightBrow, bool cameraOn, float zoom)
    {
        gl.BindFramebuffer(Framebuffer, framebuffer);
        gl.Viewport(0, 0, width, height);
        gl.Disable(0x0B71); // depth test
        gl.Disable(0x0BE2); // blending
        gl.ClearColor(0, 0.01f, 0.005f, 1);
        gl.Clear(ColorBufferBit);
        gl.UseProgram(_program);
        gl.Uniform1f(_width, width); gl.Uniform1f(_height, height);
        gl.Uniform1f(_time, time); gl.Uniform1f(_state, state);
        gl.Uniform1f(_jaw, jaw); gl.Uniform1f(_funnel, funnel);
        gl.Uniform1f(_energy, energy); gl.Uniform1f(_quality, lowQuality ? 0 : 1);
        gl.Uniform1f(_idle, idle);
        gl.Uniform1f(_waitingForOutput, waitingForOutput ? 1 : 0);
        gl.Uniform1f(_gaze, gaze);
        gl.Uniform1f(_glance, glance);
        gl.Uniform1f(_leftBrow, leftBrow);
        gl.Uniform1f(_rightBrow, rightBrow);
        gl.Uniform1f(_camera, cameraOn ? 1 : 0);
        gl.Uniform1f(_zoom, zoom);
        if (_hasVao) gl.BindVertexArray(_vao);
        gl.BindBuffer(ArrayBuffer, _buffer);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, 0, 0, IntPtr.Zero);
        gl.DrawArrays(Triangles, 0, (IntPtr)3);
    }

    public void Dispose(GlInterface gl)
    {
        if (_buffer != 0) { gl.DeleteBuffer(_buffer); _buffer = 0; }
        if (_vao != 0) { gl.DeleteVertexArray(_vao); _vao = 0; }
        if (_program != 0) { gl.DeleteProgram(_program); _program = 0; }
    }

    private const string Fragment = @"
uniform float width, height, time, state, jaw, funnel, energy, quality, idle, waitingForOutput, gaze, glance, leftBrow, rightBrow, cameraOn, zoom;
float ellipsoid(vec3 p, vec3 r) {
    float k0=length(p/r), k1=length(p/(r*r));
    return k0*(k0-1.0)/max(k1,0.0001);
}
float smin(float a,float b,float k) {
    float h=clamp(0.5+0.5*(b-a)/k,0.0,1.0);
    return mix(b,a,h)-k*h*(1.0-h);
}
float hash(vec3 p) { return fract(sin(dot(p,vec3(127.1,311.7,74.7)))*43758.5453); }
float noise(vec3 p) {
    vec3 i=floor(p), f=fract(p); f=f*f*(3.0-2.0*f);
    return mix(mix(mix(hash(i),hash(i+vec3(1,0,0)),f.x),mix(hash(i+vec3(0,1,0)),hash(i+vec3(1,1,0)),f.x),f.y),
               mix(mix(hash(i+vec3(0,0,1)),hash(i+vec3(1,0,1)),f.x),mix(hash(i+vec3(0,1,1)),hash(i+vec3(1,1,1)),f.x),f.y),f.z);
}
float blinkAmount() {
    float phase=mod(time+1.2,5.4);
    return smoothstep(4.65,4.76,phase)*(1.0-smoothstep(4.88,5.05,phase));
}
// The brow on this side of the face, blended across the middle to avoid a seam.
float browAt(float x) { return mix(leftBrow,rightBrow,smoothstep(-0.06,0.06,x)); }
// Vertical brow movement: a raise lifts the middle of the brow, a scrunch pulls down the inner end.
float browLift(float x) {
    float ax=abs(x), brow=browAt(x);
    return max(brow,0.0)*0.075*smoothstep(0.02,0.18,ax)*(1.0-smoothstep(0.40,0.56,ax))
           -max(-brow,0.0)*0.045*(1.0-smoothstep(0.08,0.48,ax));
}
// How far the skin around the brows has moved, for the wire grid.
float browShift(vec3 p) {
    return browLift(p.x)*(1.0-smoothstep(0.08,0.24,abs(p.y-0.37)))*step(0.0,p.z);
}
// All features are volumetric: skull, cheeks, brows, nose, jaw, mouth cavity and eyes.
float face(vec3 p) {
    float ax=abs(p.x);
    float head=ellipsoid(p-vec3(0,0.12,0),vec3(0.66,0.89,0.53));
    float lower=ellipsoid(p-vec3(0,-0.47-jaw*0.16,0.08),vec3(0.51,0.43,0.48));
    head=smin(head,lower,0.18);
    head=smin(head,ellipsoid(vec3(ax-0.39,p.y+0.11,p.z-0.38),vec3(0.21,0.23,0.19)),0.13);
    float knit=max(-browAt(p.x),0.0);
    head=smin(head,ellipsoid(vec3(ax-0.31+knit*0.025,p.y-0.37-browLift(p.x),p.z-0.43-knit*0.025),
                             vec3(0.26,0.105,0.15)),0.09);
    head=smin(head,ellipsoid(p-vec3(0,0.10,0.53),vec3(0.115,0.33,0.19)),0.10);
    head=smin(head,ellipsoid(p-vec3(0,-0.12,0.66),vec3(0.17,0.115,0.14)),0.09);
    // Cut sockets and a widening mouth into the front surface.
    float socket=ellipsoid(vec3(ax-0.30,p.y-0.22,p.z-0.51),
                           vec3(0.20,mix(0.115,0.018,blinkAmount()),0.20));
    head=max(head,-socket);
    float my=p.y+0.42+jaw*0.065;
    float mouth=ellipsoid(vec3(p.x,my,p.z-0.515),vec3(0.25-funnel*0.07,0.022+jaw*0.105,0.16));
    head=max(head,-mouth);
    return head;
}
vec2 scene(vec3 p) {
    float d=face(p);
    float eye=ellipsoid(vec3(abs(p.x)-0.30,p.y-0.22,p.z-0.46),
                        vec3(0.135,mix(0.050,0.008,blinkAmount()),0.07));
    return eye<d ? vec2(eye,1.0) : vec2(d,0.0);
}
vec3 normalAt(vec3 p) {
    float e=0.002;
    return normalize(vec3(scene(p+vec3(e,0,0)).x-scene(p-vec3(e,0,0)).x,
        scene(p+vec3(0,e,0)).x-scene(p-vec3(0,e,0)).x,
        scene(p+vec3(0,0,e)).x-scene(p-vec3(0,0,e)).x));
}
float gridLine(float coordinate) {
    return 1.0-smoothstep(0.04,0.16,abs(sin(coordinate*30.0)));
}
float wireGrid(vec3 p, vec3 normal) {
    // Follow the moving jaw and blend the front and side projections across the face.
    p.y+=jaw*0.16*(1.0-smoothstep(-0.55,-0.25,p.y));
    p.y-=browShift(p);
    float horizontal=gridLine(p.y);
    float front=max(gridLine(p.x),0.65*gridLine(p.x+p.y));
    float side=max(gridLine(p.z),0.65*gridLine(p.z+p.y));
    float sideWeight=smoothstep(0.3,0.8,abs(normal.x));
    return max(horizontal,mix(front,side,sideWeight));
}
void main() {
    // Fit the head to the shorter dimension, preserving margins at any aspect ratio.
    vec2 uv=(2.0*gl_FragCoord.xy-vec2(width,height))/min(width,height);
    vec3 ro=vec3(0.0,0.02,3.8);
    // Zoom narrows the view of the head only; the background flames stay put.
    vec3 rd=normalize(vec3(uv*1.08/(1.0+0.15*zoom),-2.5));
    float turn=smoothstep(0.0,0.65,idle);
    float pool=smoothstep(0.65,1.0,idle);
    float angle=(1.0-turn)*(0.12*sin(time*0.45)+(state>1.5 && state<2.5 ? 0.14*sin(time*0.7) : 0.0))
                +3.14159265*turn;
    mat2 rot=mat2(cos(angle),-sin(angle),sin(angle),cos(angle));
    ro.xz=rot*ro.xz; rd.xz=rot*rd.xz;
    ro.y-=0.02*sin(time*0.9);
    float t=0.0, glow=0.0, material=0.0; bool hit=false;
    for(int i=0;i<80;i++) {
        if(quality<0.5 && i>=44) break;
        vec3 p=ro+rd*t;
        vec2 s=scene(p); material=s.y;
        if(s.x<0.0015) { hit=true; break; }
        glow+=0.0035/(0.04+abs(s.x));
        t+=max(s.x*0.72,0.004);
        if(t>7.0) break;
    }
    vec3 col=vec3(0.001,0.008,0.003);
    // Narrow, drifting tongues beyond the silhouette, not a flat halo.
    vec2 f=uv;
    float n=noise(vec3(f.x*4.0,f.y*2.7-time*0.8,1.7));
    float curl=sin(f.y*7.0-time*1.7+n*3.0);
    float strands=pow(1.0-abs(sin(f.x*24.0+curl*2.4)),6.0)
                  *smoothstep(0.32,0.65,n);
    float veil=smoothstep(0.05,0.40,abs(f.x))*(1.0-smoothstep(0.75,0.98,abs(f.x)));
    veil*=smoothstep(-0.88,-0.55,f.y)*(1.0-smoothstep(0.67,1.0,f.y));
    col+=vec3(0.015,0.36,0.025)*strands*veil;
    col+=vec3(0.005,0.075,0.012)*min(glow,2.0);
    if(hit) {
        vec3 p=ro+rd*t, normal=normalAt(p);
        float light=0.25+0.75*max(dot(normal,normalize(vec3(-0.5,0.8,1.0))),0.0);
        float rim=pow(1.0-max(dot(normal,-rd),0.0),2.0);
        float flow=noise(p*vec3(5.5,3.6,5.5)+vec3(0,-time*1.6,0));
        float fine=quality>0.5 ? noise(p*vec3(11.0,7.0,11.0)+vec3(0,-time*2.3,1.3)) : flow;
        // Keep a subtle moving plasma texture beneath the brighter wire structure.
        float warp=sin(p.y*8.0-time*2.2+flow*5.0)*2.0+fine*3.0;
        float filament=pow(1.0-abs(sin(p.x*24.0+p.z*8.0+warp)),4.0);
        float tongues=pow(clamp((flow*0.65+fine*0.35-0.22)*1.7,0.0,1.0),1.6);
        float flicker=0.9+0.1*sin(time*7.0+flow*8.0);
        float pulse=1.0+energy*0.5+(state>1.5 && state<2.5 ? 0.1*sin(time*3.0) : 0.0);
        float wire=wireGrid(p,normal);
        vec3 base=vec3(0.003,0.025,0.005)*(0.4+light);
        vec3 plasma=vec3(0.012,0.12,0.018)*tongues+vec3(0.035,0.15,0.012)*filament;
        vec3 grid=vec3(0.045,0.75,0.12)*wire*(0.55+0.45*light);
        col=(base+plasma+grid+vec3(0.015,0.20,0.025)*rim)*flicker*pulse;
        float mouthInside=1.0-smoothstep(0.70,1.0,length(vec2(p.x/(0.25-funnel*0.07),
                              (p.y+0.42+jaw*0.065)/(0.022+jaw*0.105))));
        if(p.z>0.0 && p.z<0.50) col*=1.0-0.90*mouthInside;
        if(p.z>0.0 && material<0.5) {
            // A moving brow lights a line under it; a scrunch also creases the middle.
            float ax=abs(p.x);
            float raised=max(browAt(p.x),0.0), knit=max(-browAt(p.x),0.0);
            float browY=0.375+0.10*(ax-0.08)-0.025*knit*(1.0-smoothstep(0.08,0.40,ax))
                        +max(browLift(p.x),0.0);
            float brow=(1.0-smoothstep(0.008,0.026,abs(p.y-browY)))
                       *smoothstep(0.07,0.11,ax)*(1.0-smoothstep(0.34,0.48,ax));
            float crease=(1.0-smoothstep(0.006,0.018,abs(ax-0.045-0.15*(p.y-0.34))))
                         *smoothstep(0.27,0.32,p.y)*(1.0-smoothstep(0.42,0.49,p.y));
            col+=vec3(0.055,0.50,0.10)*max(brow*max(raised,knit),crease*knit);
        }
        if(material>0.5) {
            // Pupils move up and toward screen left while pondering.
            vec2 look=gaze*vec2(-0.060+0.030*glance,0.018);
            float iris=length(vec2((p.x-sign(p.x)*0.30-look.x)*1.15,p.y-0.22-look.y));
            float pupil=1.0-smoothstep(0.018,0.036,iris);
            float edge=1.0-smoothstep(0.04,0.13,iris);
            col=vec3(0.018,0.24,0.035)*(0.5+0.5*edge)*(1.0-0.85*pupil);
            float highlight=1.0-smoothstep(0.030,0.052,iris);
            col=mix(col,vec3(1.0,0.85,0.02),waitingForOutput*highlight);
        }
        // Listening (microphone on): red eyes with a halo on the surrounding face.
        if(state>0.5 && state<1.5 && p.z>0.0) {
            vec2 eyePos=vec2((abs(p.x)-0.30)/0.135,(p.y-0.22)/0.075);
            float eyeRadius=length(eyePos);
            if(material>0.5)
                col=mix(vec3(1.0,0.30,0.18),vec3(1.0,0.02,0.01),smoothstep(0.10,0.65,eyeRadius));
            else
                col+=vec3(0.85,0.015,0.0)*exp(-max(eyeRadius-0.8,0.0)*2.4);
        }
        // Camera on: red pupils.
        if(cameraOn>0.5 && material>0.5 && p.z>0.0) {
            vec2 look=gaze*vec2(-0.060+0.030*glance,0.018);
            float iris=length(vec2((p.x-sign(p.x)*0.30-look.x)*1.15,p.y-0.22-look.y));
            col=mix(col,vec3(1.0,0.02,0.01),1.0-smoothstep(0.030,0.052,iris));
        }
        if(pool>0.0) {
            vec2 poolPos=(p.xy-vec2(0.0,0.10))/vec2(0.66,0.89);
            float radius=length(poolPos);
            float spiral=atan(poolPos.y,poolPos.x+0.0001)*3.0+radius*11.0-time*2.2+flow*2.5;
            float bands=pow(0.5+0.5*sin(spiral),3.0);
            float center=exp(-radius*3.0);
            vec3 poolColor=vec3(0.004,0.045,0.009)+vec3(0.015,0.38,0.045)*bands
                           +vec3(0.035,0.45,0.08)*center+vec3(0.008,0.14,0.02)*flow;
            col=mix(col,poolColor,pool);
        }
    }
    OUTPUT=vec4(clamp(col,0.0,1.0),1.0);
}";
}
