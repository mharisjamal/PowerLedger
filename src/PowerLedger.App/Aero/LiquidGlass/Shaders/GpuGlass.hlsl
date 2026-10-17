// The liquid glass on the GPU path (GpuGlass.cs): Direct3D 11 shaders over the duplicated desktop, the recipe as
// Chromium runs it on the GPU, each step landing in an 8 bit texture where Chromium's intermediates are 8 bit:
//   Bright   brightness(k) on each texel of the box and a margin round it (clamped); a margin texel reads the box
//            mirrored (Skia's mirror tiling, the edge texel repeated), as Chromium's backdrop blur does. A piece over
//            its window's own content (Plan AG: a dialog, a toast) reads the window's composed glass beneath it laid over
//            the desktop, as the browser's backdrop filter reads the glass painted before the piece.
//   Across   the Gaussian across, as Skia's GPU blur reads it: the centre texel, then pairs of texels each read through
//            one bilinear tap at the pair's weighted centre (its linear kernel).
// Bright and Across leave the rounding to the 8 bit render target, as Chromium's passes do (a value half way between two
// steps, as brightness(1.1) makes of every tenth input, rounds as the hardware rounds it, not as floor(x + 0.5) would).
//   Down     the Gaussian down, the same way, at the texel the move map's move points to, mirrored into the box
//            (DisplacementField.Move and Mirror: as Chromium moves and mirrors), rounded, then through 8 bit linearRGB and
//            back (feDisplacementMap works in linearRGB). The moves are anchored at the box's top left and the mirror is
//            done here, so one map serves a piece at any size.
//   Compare  whether any texel of a rectangle differs between two textures: a frame whose change is only our own window
//            repainting (left out of capture, so the pixels are the same) is dropped without drawing.
//   Tone     the light each piece shows (its moves too), in cells 8 pixels a side, for the ink its text takes.
// Compiled by scripts/liquid-glass/compile-shaders.ps1 to GpuGlass.<entry>.cso (vs_4_0, ps_4_0, cs_5_0).

Texture2D<float4> Desktop : register(t0);   // Bright: the desktop (8 bit sRGB, or scRGB half floats on an HDR monitor)
Texture2D<float4> Source : register(t1);    // Across: Bright's output; Down: Across's output
Texture2D<float2> Moves : register(t2);     // Down: each texel's move, from the box's top left
Texture2D<float4> Under : register(t3);     // Bright, a piece over its window's content: the window's composed glass
                                            // (premultiplied), the layer the glass beneath it is drawn into
SamplerState Linear : register(s0);         // bilinear, clamped

cbuffer Glass : register(b0)
{
    int2 Box;          // the box's top left on the desktop texture
    int2 Size;         // the box's width and height
    int2 Out;          // Down: where the piece's rectangle starts on the render target
    int Margin;        // texels of margin round the box
    int Pairs;         // how many bilinear pairs each side
    int2 Limit;        // the desktop texture's size
    float Brightness;  // brightness(k)
    float SdrWhite;    // scRGB value of SDR white on an HDR desktop; 0 for an 8 bit one
    float2 SourceSize; // the size of the texture Source is, in texels
    float Centre;      // the centre texel's weight
    float Pad;
    float4 Radii;      // Down, composed: the shape's corners in pixels (top left, top right, bottom right, bottom left)
    float4 Shape;      // Down, composed: the piece as WPF shows it (scaled by a spring), left, top, right, bottom, in the
                       // box's pixels; its corners rounded by Radii, antialiased into alpha
    float4 Visible;    // Down, composed: what its ancestors' clips leave of it (a scrolled page's viewport), in the box's
                       // pixels; outside it, nothing
    float Opacity;     // Down, composed: its ancestors' opacity, a fade
    int2 UnderAt;      // Bright: where the box's top left lies on Under
    int UnderOn;       // Bright: 1 to lay Under over the desktop (a piece over its window's content), 0 for none
    float4 Taps[16];   // (offset, weight, offset, weight): the pairs' centres in texels, one side
};

float4 Fullscreen(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

float3 Round8(float3 c)
{
    return floor(c * 255 + 0.5) / 255;
}

// Skia's mirror tiling for whole texels: ..., 2, 1, 0 | 0, 1, 2, ..., n - 1 | n - 1, n - 2, ...
int Mirror(int i, int n)
{
    int period = 2 * n;
    i = ((i % period) + period) % period;
    return i < n ? i : period - 1 - i;
}

float3 ToLinear(float3 c)
{
    return c <= 0.04045 ? c / 12.92 : pow(abs((c + 0.055) / 1.055), 2.4);
}

float3 ToSrgb(float3 l)
{
    return l <= 0.0031308 ? l * 12.92 : 1.055 * pow(abs(l), 1 / 2.4) - 0.055;
}

// A box texel as the browser would have it: 8 bit sRGB. An HDR desktop's scRGB is brought to SDR white, clamped,
// encoded and rounded, as Windows shows SDR content there. Under a piece over its window's content, the window's glass
// beneath it (premultiplied) is laid over the desktop first; past the layer there is none.
float3 Fetch(int2 q)
{
    float3 c = Desktop.Load(int3(clamp(Box + q, int2(0, 0), Limit - 1), 0)).rgb;
    if (SdrWhite > 0) c = Round8(ToSrgb(saturate(c / SdrWhite)));
    if (UnderOn != 0)
    {
        uint w, h;
        Under.GetDimensions(w, h);
        int2 u = UnderAt + q;
        if (all(u >= 0) && u.x < (int)w && u.y < (int)h)
        {
            float4 l = Under.Load(int3(u, 0));
            c = l.rgb + (1 - l.a) * c;
        }
    }
    return c;
}

float4 Bright(float4 position : SV_Position) : SV_Target
{
    int2 p = int2(position.xy) - Margin;
    return float4(min(Fetch(int2(Mirror(p.x, Size.x), Mirror(p.y, Size.y))) * Brightness, 1), 1);
}

// The Gaussian along axis at texel centre t (in texels) of Source, unrounded.
float3 Blur(float2 t, float2 axis)
{
    float3 sum = Source.SampleLevel(Linear, t / SourceSize, 0).rgb * Centre;
    for (int i = 0; i < Pairs; i++)
    {
        float4 tap = Taps[i >> 1];
        float2 ow = (i & 1) == 0 ? tap.xy : tap.zw;
        sum += (Source.SampleLevel(Linear, (t + axis * ow.x) / SourceSize, 0).rgb + Source.SampleLevel(Linear, (t - axis * ow.x) / SourceSize, 0).rgb) * ow.y;
    }
    return sum;
}

float4 Across(float4 position : SV_Position) : SV_Target
{
    int2 p = int2(position.xy);
    return float4(Blur(float2(p.x + Margin, p.y) + 0.5, float2(1, 0)), 1);
}

// How much of the pixel at centre q lies inside the shape: its rounded rectangle, antialiased over a pixel across each
// edge and each corner's arc, and within the visible rectangle.
float Cover(float2 q)
{
    if (q.x < Visible.x || q.y < Visible.y || q.x > Visible.z || q.y > Visible.w) return 0;
    float2 lo = Shape.xy, hi = Shape.zw, mid = (lo + hi) / 2;
    float r = q.x < mid.x ? (q.y < mid.y ? Radii.x : Radii.w) : (q.y < mid.y ? Radii.y : Radii.z);
    float2 inner = float2(q.x < mid.x ? lo.x + r : hi.x - r, q.y < mid.y ? lo.y + r : hi.y - r);
    float2 d = max(abs(q - mid) - (abs(inner - mid)), 0);
    float edge = saturate(min(min(q.x - lo.x, hi.x - q.x), min(q.y - lo.y, hi.y - q.y)) + 0.5);
    return r > 0 && d.x > 0 && d.y > 0 ? saturate(r - length(d) + 0.5) * edge : edge;
}

// Skia's mirror tiling of a point into 0 to n, then the texel it falls in (DisplacementField.Mirror).
int MirrorPoint(float v, int n)
{
    float period = 2.0 * n;
    v -= period * floor(v / period);
    if (v >= n) v = period - v;
    return clamp(int(floor(v)), 0, n - 1);
}

float4 Down(float4 position : SV_Position) : SV_Target
{
    int2 p = int2(position.xy) - Out;
    float2 m = Moves.Load(int3(p, 0));
    int2 s = int2(MirrorPoint(p.x + 0.5 + m.x, Size.x), MirrorPoint(p.y + 0.5 + m.y, Size.y));
    float3 c = Round8(Blur(float2(s.x, s.y + Margin) + 0.5, float2(0, 1)));
    float a = Cover(float2(p) + 0.5) * Opacity;
    return float4(ToSrgb(Round8(ToLinear(c))) * a, a);
}

Texture2D<float4> Now : register(t0);
Texture2D<float4> Before : register(t1);
RWByteAddressBuffer Differs : register(u0);

cbuffer Area : register(b1)
{
    int2 Origin;   // the rectangle's top left on both textures
    int2 Extent;   // its width and height
    int Slot;      // which word of Differs to set: one per window
};

[numthreads(16, 16, 1)]
void Compare(uint3 id : SV_DispatchThreadID)
{
    if (any(int2(id.xy) >= Extent)) return;
    int3 q = int3(Origin + int2(id.xy), 0);
    if (any(Now.Load(q) != Before.Load(q))) Differs.Store(Slot * 4, 1);
}

RWByteAddressBuffer Tones : register(u0);

cbuffer Tone : register(b2)
{
    int2 ToneBox;          // the piece's box's top left on the desktop texture
    int2 ToneSize;         // the box's width and height (what the moves mirror into)
    int2 ToneOrigin;       // the region read, in the box's pixels: its top left
    int2 ToneExtent;       // and its width and height
    int2 ToneCells;        // the cells across and down the region
    int ToneFirst;         // the piece's first cell in Tones (a word a cell)
    float ToneBrightness;  // brightness(k), as Bright applies it
    float ToneSdrWhite;    // as SdrWhite
    float3 TonePad;
};

// Tone (Plan AD): the light of what a piece's glass shows, in cells about 8 pixels a side, for the ink its text takes
// (BackdropTone, GlassInk). A thread a cell, 2 by 2 samples across it, each read where the piece's move map takes it,
// mirrored into the box, as Down reads it (the blur left out), brightened as Bright does; their mean in linear light,
// written as an opaque 8 bit sRGB colour in one word (blue lowest, then green, red, and 255: a clear word is unwritten).
[numthreads(8, 8, 1)]
void Tone(uint3 id : SV_DispatchThreadID)
{
    if (any(int2(id.xy) >= ToneCells)) return;
    uint w, h;
    Desktop.GetDimensions(w, h);
    float2 cell = float2(ToneExtent) / float2(ToneCells);
    float3 sum = 0;
    for (uint k = 0; k < 4; k++)
    {
        float2 at = (float2(id.xy) + (float2(k & 1, k >> 1) + 0.5) / 2) * cell;
        int2 p = min(ToneOrigin + int2(at), ToneOrigin + ToneExtent - 1);
        float2 m = Moves.Load(int3(p, 0));
        int2 s = int2(MirrorPoint(p.x + 0.5 + m.x, ToneSize.x), MirrorPoint(p.y + 0.5 + m.y, ToneSize.y));
        int2 q = clamp(ToneBox + s, int2(0, 0), int2(w, h) - 1);
        float3 c = Desktop.Load(int3(q, 0)).rgb;
        if (ToneSdrWhite > 0) c = ToSrgb(saturate(c / ToneSdrWhite));
        sum += ToLinear(min(c * ToneBrightness, 1));
    }
    uint3 code = uint3(round(ToSrgb(saturate(sum / 4)) * 255));
    Tones.Store((ToneFirst + id.y * ToneCells.x + id.x) * 4, 0xFF000000u | (code.r << 16) | (code.g << 8) | code.b);
}
