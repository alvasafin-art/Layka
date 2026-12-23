using System.Runtime.CompilerServices;
using System.Numerics;

namespace Layka.Vision;

/// <summary>Develops a connected patch of the measured surface into material coordinates.
/// A least-squares connection and material chart reconcile 3D edge lengths over the entire patch.</summary>
internal sealed class StampChart
{
    private readonly int left, top, width, height, mapHeight;
    private readonly Vector2[] material;
    private readonly bool[] reached;
    private readonly byte[] links;
    private Vector2 offset;
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public StampChart(StampGeometry surface, Vector2 center, float extent)
    {
        mapHeight = surface.Height;
        // One sample beyond the footprint for bilinear reconstruction.
        left = Math.Clamp((int)MathF.Floor((center.X-extent)*mapHeight)-1,0,surface.Width-1);
        top = Math.Clamp((int)MathF.Floor((center.Y-extent)*mapHeight)-1,0,mapHeight-1);
        width = Math.Clamp((int)MathF.Ceiling((center.X+extent)*mapHeight)+1,left+1,surface.Width)-left;
        height = Math.Clamp((int)MathF.Ceiling((center.Y+extent)*mapHeight)+1,top+1,mapHeight)-top;
        int count = width * height;
        material = new Vector2[count];
        reached = new bool[count];
        var edges = links = new byte[count];
        var pixels = new int[count];
        var queue = new int[count];
        int seed = surface.Index(center);
        int start = (seed/surface.Width-top)*width+seed%surface.Width-left;
        if (surface.Points[seed].Z <= 0) return;
        float scale=surface.Focal/surface.Points[seed].Z;
        // The half diagonal of a rectangular print never exceeds its largest side.
        // Neighbouring folds outside that physical neighbourhood should not guide the fit.
        float support=(extent/1.32f+2f/mapHeight)/scale;
        reached[start]=true;
        queue[0]=start;
        int total=1;
        for(int head=0;head<total;head++)
        {
            int i=queue[head],x=i%width,y=i/width;
            int pixel=(top+y)*surface.Width+left+x;
            pixels[i]=pixel;
            for(int k=0;k<4;k++)
            {
                if((surface.Edges[pixel]&(1<<k))==0) continue;
                int nx=x+StampGeometry.DX[k],ny=y+StampGeometry.DY[k];
                if((uint)nx>=width || (uint)ny>=height) continue;
                int neighbour=(top+ny)*surface.Width+left+nx;
                if(Vector3.DistanceSquared(surface.Points[neighbour],surface.Points[seed])>support*support) continue;
                edges[i] |= (byte)(1<<k);
                int j=ny*width+nx;
                if(reached[j]) continue;
                reached[j]=true;
                queue[total++]=j;
            }
        }
        var horizontal=new Vector3[count];
        var right=new float[count]; var down=new float[count];
        foreach(int i in queue.AsSpan(0,total))
            horizontal[i]=Transport(Vector3.UnitX,Vector3.UnitZ,surface.Normals[pixels[i]]);

        // Fit a smoothly transported frame to all edges, including cycles. A
        // single propagation tree can introduce directional seams on curved cloth.
        float Turn(int a,int b)
        {
            var na=surface.Normals[pixels[a]]; var nb=surface.Normals[pixels[b]];
            var transported=Transport(horizontal[a],na,nb);
            return MathF.Atan2(Vector3.Dot(transported,Vector3.Cross(nb,horizontal[b])),Vector3.Dot(transported,horizontal[b]));
        }
        foreach(int i in queue.AsSpan(0,total))
        {
            if((edges[i]&2)!=0) right[i]=Turn(i,i+1);
            if((edges[i]&8)!=0) down[i]=Turn(i,i+width);
        }
        var solver=new StampPoisson(width,edges,start);
        var angle=solver.Integrate(right,down,queue.AsSpan(0,total));
        foreach(int i in queue.AsSpan(0,total))
        {
            var (sin,cos)=MathF.SinCos(angle[i]);
            horizontal[i]=horizontal[i]*cos+Vector3.Cross(surface.Normals[pixels[i]],horizontal[i])*sin;
        }
        Vector2 Edge(int i,int j)
        {
            var a=surface.Normals[pixels[i]]; var b=surface.Normals[pixels[j]];
            var mid=Vector3.Normalize(a+b);
            var axis=Vector3.Normalize(Transport(horizontal[i],a,mid)+Transport(horizontal[j],b,mid));
            var delta=surface.Points[pixels[j]]-surface.Points[pixels[i]];
            var local=new Vector2(Vector3.Dot(delta,axis),Vector3.Dot(delta,Vector3.Cross(mid,axis)));
            float length=local.Length();
            return length>0?local*(scale*delta.Length()/length):Vector2.Zero;
        }
        var rightY=new float[count]; var downY=new float[count];
        foreach(int i in queue.AsSpan(0,total))
        {
            if((edges[i]&2)!=0) {var v=Edge(i,i+1);right[i]=v.X;rightY[i]=v.Y;}
            if((edges[i]&8)!=0) {var v=Edge(i,i+width);down[i]=v.X;downY[i]=v.Y;}
        }
        float[] Horizontal() => solver.Integrate(right, down, queue.AsSpan(0,total));
        var solveU = total >= 10000 ? Task.Run(Horizontal) : null;
        var vCoord = solver.Integrate(rightY, downY, queue.AsSpan(0,total));
        var u = solveU?.GetAwaiter().GetResult() ?? Horizontal();
        foreach(int i in queue.AsSpan(0,total)) material[i]=new(u[i],vCoord[i]);
        offset = Sample(center,out _);
    }

    // Minimal rotation between adjacent oriented tangent planes (Rodrigues).
    private static Vector3 Transport(Vector3 axis,Vector3 from,Vector3 to)
    {
        var cross=Vector3.Cross(from,to);
        var rotated=axis+Vector3.Cross(cross,axis)+Vector3.Cross(cross,Vector3.Cross(cross,axis))/Math.Max(1e-6f,1+Vector3.Dot(from,to));
        return Vector3.Normalize(rotated-to*Vector3.Dot(rotated,to));
    }

    // Bilinear sampling of reached nodes is a convex combination. A cell can
    // contribute only when its four samples do not all lie outside the same edge.
    public SkiaSharp.SKRect Footprint(float span, float aspect, float cosine, float sine)
    {
        var codes = new byte[width + 1];
        Array.Fill(codes, (byte)15);
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            byte upperLeft = 15, previous = 15;
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                byte code = 15;
                if (reached[i])
                {
                    var uv = material[i] - offset;
                    float u = cosine * uv.X + sine * uv.Y;
                    float v = (-sine * uv.X + cosine * uv.Y) * aspect;
                    code = (byte)((u < -.51f*span ? 1 : u > .51f*span ? 2 : 0) |
                                  (v < -.51f*span ? 4 : v > .51f*span ? 8 : 0));
                }
                byte upper = codes[x];
                if ((upperLeft & upper & previous & code) == 0)
                {
                    minX = Math.Min(minX,x-1); maxX = Math.Max(maxX,x);
                    minY = Math.Min(minY,y-1); maxY = Math.Max(maxY,y);
                }
                upperLeft = upper;
                previous = codes[x] = code;
            }
        }
        return maxX < minX ? default : new((left+minX-.5f)/mapHeight, (top+minY-.5f)/mapHeight,
            (left+maxX+1.5f)/mapHeight, (top+maxY+1.5f)/mapHeight);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Sample(Vector2 p,out float coverage) => Sample(p,out coverage,out _);

    internal Vector2 Sample(Vector2 p,out float coverage,out StampChartCut cut)
    {
        cut = default;
        float x=Math.Clamp(p.X*mapHeight-.5f-left,0,width-1), y=Math.Clamp(p.Y*mapHeight-.5f-top,0,height-1);
        int ix=(int)x, iy=(int)y, jx=Math.Min(ix+1,width-1), jy=Math.Min(iy+1,height-1);
        float u=x-ix, v=y-iy;
        int i00=iy*width+ix, i10=iy*width+jx, i01=jy*width+ix, i11=jy*width+jx;
        int corners=(reached[i00]?1:0)|(reached[i10]?2:0)|(reached[i01]?4:0)|(reached[i11]?8:0);
        float a=reached[i00]?(1-u)*(1-v):0, b=reached[i10]?u*(1-v):0;
        float c=reached[i01]?(1-u)*v:0, d=reached[i11]?u*v:0;
        coverage=Math.Clamp(a+b+c+d,0,1);
        if (coverage<1e-7f) return default;
        if (corners==15) return (material[i00]*a+material[i10]*b+material[i01]*c+material[i11]*d)/coverage-offset;

        // Renormalizing only the reached UVs pulls the sample toward the last
        // node at a cut. Continue the local tangent to the true sample position.
        Vector2 value=default, dx=default, dy=default;
        Accumulate(i00,x-ix,y-iy,a);
        Accumulate(i10,x-jx,y-iy,b);
        Accumulate(i01,x-ix,y-jy,c);
        Accumulate(i11,x-jx,y-jy,d);
        cut = new(left+ix,top+iy,left+jx,top+jy,corners,dx/coverage,dy/coverage);
        return value/coverage-offset;

        void Accumulate(int index,float localX,float localY,float weight)
        {
            if (weight<=0) return;
            var gx = Slope(index,1,1,2,width,4,8);
            var gy = Slope(index,width,4,8,1,1,2);
            value += (material[index]+gx*localX+gy*localY)*weight;
            dx += gx*weight;
            dy += gy*weight;
        }
    }

    private Vector2 Slope(int index,int stride,int back,int forward,int crossStride,int crossBack,int crossForward)
    {
        if (Difference(index,stride,back,forward,out var gradient)) return gradient;
        // A narrow part may only have support one row or column inward.
        if ((links[index]&crossBack)!=0 && Difference(index-crossStride,stride,back,forward,out gradient)) return gradient;
        return (links[index]&crossForward)!=0 && Difference(index+crossStride,stride,back,forward,out gradient)
            ? gradient : Vector2.Zero;
    }

    private bool Difference(int index,int stride,int back,int forward,out Vector2 gradient)
    {
        bool before=(links[index]&back)!=0, after=(links[index]&forward)!=0;
        int a=before?index-stride:index, b=after?index+stride:index;
        gradient=(material[b]-material[a])*(before && after ? .5f : 1f);
        return before || after;
    }
}

internal readonly record struct StampChartCut(int Left, int Top, int Right, int Bottom, int Reached, Vector2 Dx, Vector2 Dy)
{
    public bool IsPartial => Reached != 0;
}
