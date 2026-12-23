// Fresh Game in Unity Play Mode, Jungle Shrine (7), before choosing a team.
// Probe the same live SkatRoute objects, without forcing or moving any vehicle.
using UnityEngine;
using Unity.Mathematics;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;
var g=GameManager.Single;
var w=WorldGeneratorInit.Inst;
if(!Application.isPlaying || WorldGeneratorInit.MapIdx!=7 || !g || g.player || !w || g.GameComplete)
    throw new System.Exception("Expected a fresh Jungle Shrine in Play Mode.");
var map=w.maps[7];
var started=Time.realtimeSinceStartup;
async Task Tick()
{
    if(!Application.isPlaying || !g || g.player || g.GameComplete || Time.realtimeSinceStartup-started>180)
        throw new System.Exception("Diagnostic interrupted");
    await Task.Yield();
}
while(!g.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready) await Tick();
int old=map.vehiclesPerTeam;
if(SkatFleet.Count!=6)
{
    try {map.vehiclesPerTeam=3;SkatFleet.Install(w,map,map.terrainStyle);}
    finally {map.vehiclesPerTeam=old;}
}
var slots=Enumerable.Range(0,6).ToArray();
while(slots.Any(i=>!SkatFleet.At(i)))await Tick();
var nav=Pathfinder.Single.Navigator;
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var field=typeof(SkatDriver).GetField("route",flags);
var type=field.FieldType;
var routes=slots.Select(i=>field.GetValue(SkatFleet.At(i).Pilot)).ToArray();
var start=slots.Select(i=>SkatFleet.At(i).transform.position).ToArray();
var begin=routes.Select(r=>(System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>)type.GetMethod("Begin").CreateDelegate(typeof(System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>),r)).ToArray();
var busy=routes.Select(r=>(System.Func<bool>)type.GetProperty("Searching").GetMethod.CreateDelegate(typeof(System.Func<bool>),r)).ToArray();
var advance=routes.Select(r=>(System.Action<SurfaceNavigator>)type.GetMethod("Advance").CreateDelegate(typeof(System.Action<SurfaceNavigator>),r)).ToArray();
var search=type.GetField("search",flags);
var visits=search.FieldType.GetField("visits");
var len=visits.FieldType.GetProperty("Length");
var reset=type.GetMethod("Reset");
var orders=typeof(SkatDriver).GetField("orders",flags);
var arena=orders.FieldType.GetField("arena",flags);
var zones=slots.Select(i=>(Vector3[])arena.FieldType.GetField("Zones").GetValue(arena.GetValue(orders.GetValue(SkatFleet.At(i).Pilot)))).ToArray();
var rows=new List<string>();
int Floor(int x,int z)
{
    var bits=nav.field.Blocks(x,z);
    for(int y=50;y>0;y--) if((bits&(1UL<<(y-1)))!=0)return y;
    return 0;
}
var stairs=Enumerable.Range(150,28).Select(z=>Floor(250,z)).ToArray();
var west=Enumerable.Range(0,49).Select(dx=>Floor(209-dx,106)).ToArray();
var east=Enumerable.Range(0,49).Select(dx=>Floor(291+dx,106)).ToArray();
try
{
    for(int test=-3;test<zones[0].Length;test++)
    {
        foreach(var i in slots)
        {
            bool first=i%2==0;
            var goal=test>=0?zones[i][test]:test==-3?new Vector3(250,23,first?108:410):
                test==-2?new Vector3(250,23,first?144:374):
                new Vector3(start[i].x<250?166:334,19,first?106:412);
            begin[i](nav,start[i],goal,Vector3.zero);
        }
        while(busy.Any(fn=>fn()))
        {
            foreach(int i in slots) if(busy[i]()) advance[i](nav);
            await Tick();
        }
        var row=string.Join(",",slots.Select(i=>SkatFleet.At(i).Pilot.PointCount+"/"+len.GetValue(visits.GetValue(search.GetValue(routes[i])))));
        rows.Add(test+" "+row);
        foreach(var r in routes)reset.Invoke(r,null);
    }
    // Sample the actual swept hull in the direction of travel before vehicles depart.
    var firstRoute=routes[0];
    var s=search.GetValue(firstRoute);
    var road=s.GetType().GetField("road").GetValue(s);
    var step=road.GetType().GetMethod("StepMask");
    string Run(int x,int z,int dx,int dz,int h,int total)
    {
        var bad=new List<string>();
        for(int i=0;i<total*2;i++)
        {
            int2 p=new int2(x*2+i*dx,z*2+i*dz);
            int fx=p.x/2,fz=p.y/2;
            int y=0;
            var blocks=Pathfinder.Single.Navigator.field.Blocks(fx,fz);
            for(int j=32;j>0;j--)if((blocks&(1UL<<(j-1)))!=0){y=j;break;}
            if(!(bool)step.Invoke(road,new object[]{p,h,y}))bad.Add($"{p.x*.5f}/{p.y*.5f}");
        }
        return $"{bad.Count} failed of {total*2}, first: "+string.Join(" ",bad.GetRange(0,Mathf.Min(10,bad.Count)));
    }
    var failedSteps=new {stair=Run(250,144,0,1,2,42),plusX=Run(284,106,1,0,0,50),minusX=Run(216,106,-1,0,4,50)};
    return new {map=7,failedSteps,start=start.Select(p=>p.ToString()).ToArray(),goals=zones[0].Select(z=>z.ToString()).ToArray(),rows,stairs,west,east,fragments=w.StructuralIntegrity.ActiveFragmentCount,revision=nav.Revision};
}
finally {foreach(var r in routes)reset.Invoke(r,null);}
