using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace CinderiaMilfy
{
    // Resolve lazily so the plugin can still load after a game update.
    internal static class GameApi
    {
        static readonly Dictionary<(Type,string),MemberInfo> members = new Dictionary<(Type,string),MemberInfo>();
        static readonly Dictionary<string,Type> types = new Dictionary<string,Type>();
        internal static Type TypeOf(string name)
        {
            if (!types.TryGetValue(name,out var t))
                types[name] = t = Type.GetType("Rogue."+name+", Assembly-CSharp",true);
            return t;
        }

        internal static object Read(object obj,string name)
        {
            if (obj == null || (obj is UnityEngine.Object unity && !unity)) return null;
            var type = obj as Type ?? obj.GetType();
            if (!members.TryGetValue((type,name),out var m))
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                for (var t=type; t!=null && m==null; t=t.BaseType)
                    m = (MemberInfo)t.GetField(name,flags) ?? t.GetProperty(name,flags);
                members[(type,name)] = m;
            }
            var target = obj is Type ? null : obj;
            return m is FieldInfo f ? f.GetValue(target) : (m as PropertyInfo)?.GetValue(target);
        }
        internal static bool Flag(object obj,string name) => Value<bool>(obj,name);
        internal static object Static(string type,string name) => Read(TypeOf(type),name);
        internal static MonoBehaviour Room => Static("WavesManager","Inst") as MonoBehaviour;
        static readonly Type menu=Type.GetType("Game_主菜单, Assembly-CSharp");
        static readonly Type interaction=Type.GetType("I可交互, Assembly-CSharp");
        static readonly Type selection=Type.GetType("Select, Assembly-CSharp");
        // Cache typed getters for hot value reads to avoid reflection boxing each frame.
        static class Getters<T>
        {
            internal static readonly Dictionary<(Type,string),Func<object,T>> Cache=new Dictionary<(Type,string),Func<object,T>>();
        }
        static T Value<T>(object obj,string name)
        {
            if(obj==null || (obj is UnityEngine.Object u && !u)) return default;
            var type=obj as Type ?? obj.GetType();
            var cache=Getters<T>.Cache;
            if(!cache.TryGetValue((type,name),out var get))
            {
                var arg=Expression.Parameter(typeof(object));
                MemberInfo member=null;
                if(name=="Alive") member=type.GetMethod(name,Type.EmptyTypes);
                else
                {
                    Read(obj,name);
                    members.TryGetValue((type,name),out member);
                }
                if(member!=null)
                {
                    bool isStatic=member is FieldInfo field ? field.IsStatic :
                        (member as MethodInfo ?? (member as PropertyInfo)?.GetGetMethod(true))?.IsStatic==true;
                    var instance=isStatic ? null : Expression.Convert(arg,member.DeclaringType);
                    Expression body=member is MethodInfo method ? Expression.Call(instance,method) :
                        Expression.MakeMemberAccess(instance,member);
                    if(body.Type==typeof(T)) get=Expression.Lambda<Func<object,T>>(body,arg).Compile();
                }
                cache[(type,name)]=get;
            }
            return get==null ? default : get(obj);
        }
        internal static bool Fighting(MonoBehaviour room,out bool fighting)
        {
            fighting=Flag(room,"战斗中");
            return Getters<bool>.Cache[(room.GetType(),"战斗中")]!=null;
        }
        internal static bool Busy => Flag(interaction,"锁");
        internal static bool Selected(MonoBehaviour o) => ReferenceEquals(Read(selection,"Selected"),o);
        internal static MonoBehaviour Player()
        {
            var p = Static("Units.Character","Inst") as MonoBehaviour;
            if (!p || !p.isActiveAndEnabled || Flag(p,"死亡中") || Value<float>(p,"hp")<=0) return null;
            var game=TypeOf("Game");
            if (!Flag(p,"Alive") || Flag(menu,"在主菜单") ||
                !Flag(game,"局内") || Flag(game,"主菜单") ||
                Flag(game,"进入下一关中")) return null;
            return p;
        }

        internal static bool Hostile(MonoBehaviour e) =>
            e && e.isActiveAndEnabled && TypeOf("Units.Creep").IsInstanceOfType(e) &&
            e.CompareTag("Creep") && Value<float>(e,"hp")>0 &&
            !Flag(e,"魅惑") && !Flag(e,"出生中") && !Flag(e,"发呆中") && !Flag(e,"不显示");

        internal static bool Vulnerable(MonoBehaviour e) => Hostile(e) &&
            !Flag(e,"无敌") && !Flag(e,"不死") && !Flag(e,"伤害免疫") &&
            Value<float>(e,"hp本地预测是这个数")>0 &&
            Read(e,"_renderer") is Renderer r && r && r.enabled;

        // Scale Milfy's final attack power after the hero ATK clamp, including fallback.
        const float DamageMultiplier=2f;
        static MethodInfo damage, makeContext, toTarget;
        static Type context;
        internal static CompanionBrain Active;
        internal static bool Ready;
        internal static void Install()
        {
            var unit=TypeOf("Units.Unit");
            context=TypeOf("Skills.Context");
            var target=TypeOf("Target");
            damage=unit.GetMethod("TakeDamage",new[]{context,typeof(Vector3)});
            makeContext=context.GetMethod("GetFromPool",new[]{TypeOf("Skills.Skill"),target});
            toTarget=target.GetMethod("op_Implicit",new[]{unit});
            if (damage==null || makeContext==null || toTarget==null ||
                TypeOf("Units.Creep")==null || TypeOf("WavesManager")==null)
                throw new MissingMethodException("combat");
            var harmony=new Harmony("local.cinderia.milfy");
            harmony.Patch(damage,postfix:new HarmonyMethod(typeof(GameApi),nameof(Impact)));
            harmony.Patch(AccessTools.Method(TypeOf("Units.Creep"),"OnAnimFlashStart",new[]{typeof(float)}),
                postfix:new HarmonyMethod(typeof(GameApi),nameof(Windup)));
            // Chest rewards may be unparented by the time they land.
            harmony.Patch(AccessTools.Method(TypeOf("Items.可拾取物"),"Awake"),
                postfix:new HarmonyMethod(typeof(GameApi),nameof(Origin)));
            harmony.Patch(AccessTools.Method(TypeOf("Items.道具"),"Init"),
                prefix:new HarmonyMethod(typeof(GameApi),nameof(Origin)));
            foreach(var name in new[]{"道具碎片","书页","蜡烛"})
                harmony.Patch(AccessTools.Method(TypeOf("Items."+name),"Jump"),
                    prefix:new HarmonyMethod(typeof(GameApi),nameof(Origin)));
            var bullet=Type.GetType("Rogue.Skills.Bullets.Bullet, Assembly-CSharp");
            var tick=bullet?.GetMethod("LogicalUpdate",Type.EmptyTypes);
            if(tick!=null)
            {
                harmony.Patch(tick,postfix:new HarmonyMethod(typeof(GameApi),nameof(AfterShot)));
                var fire=bullet.GetMethod("Fire",new[]{context,typeof(Vector3),target});
                if(fire!=null) harmony.Patch(fire,postfix:new HarmonyMethod(typeof(GameApi),nameof(ResetShot)));
            }
            Ready=true;
        }

        // Movement can run in a separate component between Bullet updates.
        sealed class Track { public Track(){} internal Vector3 Last; internal bool Valid; }
        static readonly ConditionalWeakTable<MonoBehaviour,Track> tracks=new ConditionalWeakTable<MonoBehaviour,Track>();
        static void ResetShot(MonoBehaviour __instance,Vector3 __1)
        {
            if(!__instance) return;
            var track=tracks.GetOrCreateValue(__instance);
            track.Last=__1;
            track.Valid=true;
        }

        static void AfterShot(MonoBehaviour __instance)
        {
            try
            {
                if(!Ready || !Active || !__instance || !__instance.isActiveAndEnabled) return;
                var end=__instance.transform.position;
                var track=tracks.GetOrCreateValue(__instance);
                var start=track.Last;
                track.Last=end;
                if(!track.Valid){ track.Valid=true; return; }
                var delta=end-start;
                var offset=Active.transform.position-start;
                delta.y=offset.y=0;
                float length=delta.sqrMagnitude;
                if(length<.000001f || length>100) return;
                float t=Vector3.Dot(offset,delta)/length;
                if(t<0 || (offset-delta*Mathf.Min(t,1)).sqrMagnitude>4 ||
                    (offset-delta*t).sqrMagnitude>.36f) return;
                var ctx=Read(__instance,"context");
                var source=Read(ctx,"unit") as MonoBehaviour;
                if(!Hostile(source)) return;
                float amount=Value<float>(ctx,"伤害");
                Active.Threat(source,amount>0 ? amount : 8f,t<=1);
            }
            catch(Exception ex){ Warn(ex); }
        }

        internal static void Give(MonoBehaviour item,bool supply)
        {
            if(supply) AccessTools.Method(item.GetType(),"Hit",Type.EmptyTypes)?.Invoke(item,null);
            else if(!(Read(item,"捡过") is bool))
            {
                string method=item.GetType().Name=="道具" ? "拾取道具" : "OnPick";
                AccessTools.Method(item.GetType(),method,new[]{typeof(bool)})?.Invoke(item,new object[]{false});
            }
        }

        static void Windup(MonoBehaviour __instance,float __0)
        {
            try { if(Ready && Active && Hostile(__instance)) Active.Telegraph(__instance,__0); }
            catch(Exception ex){ Warn(ex); }
        }

        static void Origin(MonoBehaviour __instance)
        {
            try
            {
                if (!Cargo.Supported(__instance)) return;
                if(TypeOf("Items.物资").IsInstanceOfType(__instance)) Cargo.NewSpawn(__instance);
                var trace=new System.Diagnostics.StackTrace(false);
                for(int i=1;i<trace.FrameCount;i++)
                {
                    var type=trace.GetFrame(i)?.GetMethod()?.DeclaringType?.FullName;
                    if (Cargo.Chest(type))
                    {
                        Cargo.Exclude(__instance);
                        return;
                    }
                }
            }
            catch(Exception ex) { Ready=false; Warn(ex); }
        }

        static float nextWarning;
        internal static void Warn(Exception ex)
        {
            if(Time.unscaledTime<nextWarning) return;
            nextWarning=Time.unscaledTime+8;
            Debug.LogWarning("Milfy: "+ex.GetBaseException());
        }

        static void Impact(MonoBehaviour __instance,object __0,float __result)
        {
            try
            {
                var brain=Active;
                if (!brain || !brain.Target || !__instance || __instance.gameObject!=brain.Target ||
                    !(__result>0) || !Ready) return;
                var source=Read(__0,"unit") as MonoBehaviour;
                if(Hostile(source)) brain.Hit(source,__result);
            }
            catch(Exception ex) { Warn(ex); }
        }

        internal static float Strike(MonoBehaviour hero,MonoBehaviour enemy,Vector3 origin)
        {
            var skill=Read(hero,"LightAttack") as MonoBehaviour;
            var stats=Read(hero,"属性");
            if (!Ready || !hero || !enemy || !skill || stats==null || context==null ||
                damage==null || makeContext==null || toTarget==null) return 0;
            var unitField=context.GetField("unit");
            var damageField=context.GetField("伤害");
            var statsField=context.GetField("属性");
            var critField=context.GetField("暴击伤害");
            if(unitField==null || damageField==null || statsField==null || critField==null) return 0;
            var copy=stats.GetType().GetMethod("Clone",Type.EmptyTypes)?.Invoke(stats,null);
            if(copy==null) return 0;
            var target=toTarget.Invoke(null,new object[]{enemy});
            if(target==null) return 0;
            var ctx=makeContext.Invoke(null,new[]{skill,target});
            if(ctx==null) return 0;
            float power=Read(skill,"ATK") is float atk && atk>0 ? Mathf.Clamp(.55f*atk,3,36) : 6;
            unitField.SetValue(ctx,hero);
            damageField.SetValue(ctx,power*DamageMultiplier);
            statsField.SetValue(ctx,copy);
            critField.SetValue(ctx,1f);
            return (float)damage.Invoke(enemy,new[]{ctx,(object)origin});
        }
    }
}
