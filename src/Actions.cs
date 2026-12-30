using System;
using System.Collections;
using UnityEngine;
using static CinderiaMilfy.GameApi;

namespace CinderiaMilfy
{
    public sealed partial class CompanionBrain
    {
        readonly Cargo cargo=new Cargo();
        MonoBehaviour enemy, victim, pickup, caster;
        string action;
        float started,duration,nextAttack,nextDodge,immune,nextScan,nextSearch,health=MaxHp,nextHeal,nextDelivery;
        const float MaxHp=60f, AttackCooldown=.91f;
        public float Health => health;
        public float MaxHealth => MaxHp;
        bool request,delivering;
        float Progress => Mathf.Clamp01((Time.time-started)/duration);
        Vector3 motion;
        bool committed,left,failed,engaged;
        Vector3 Here => transform.position;
        Vector3 Hero => Target.transform.position;
        float Distance(Component c) => Vector3.Distance(Here,c.transform.position);

        void OnEnable() => Active=this;
        void OnDisable()
        {
            if(Active==this) Active=null;
            Restore();
        }
        void Restore()
        {
            try { cargo.Release(); }
            catch(Exception ex) { Warn(ex); }
        }
        void Fail(Exception ex)
        {
            failed=true;
            engaged=false;
            action=null;
            Restore();
            Warn(ex);
        }

        void Begin(string key,float seconds,Vector3 point)
        {
            action=key;
            started=Time.time;
            duration=seconds;
            committed=false;
            followVelocity=Vector3.zero;
            var cam=Camera.main;
            left=Vector3.Dot(point-Here,cam ? cam.transform.right : Vector3.right)<0;
        }

        bool Evade(MonoBehaviour attacker)
        {
            if(Time.time<nextDodge || health<=0 || action=="hurt" || action=="dodge") return false;
            var away=Vector3.ProjectOnPlane(Here-attacker.transform.position,Vector3.up).normalized;
            if(away.sqrMagnitude<.01f) away=Vector3.forward;
            var side=Vector3.Cross(Vector3.up,away);
            if(Vector3.Dot(side,Hero-Here)<0) side=-side;
            motion=(side+.35f*away).normalized*1.95f;
            Begin("dodge",.32f,Here+motion);
            nextDodge=Time.time+1.55f;
            immune=Time.time+.32f;
            enemy=null; nextScan=0;
            Debug.Log("Milfy dodge");
            return true;
        }

        internal void Hit(MonoBehaviour attacker,float damage)
        {
            if(attacker && Distance(attacker)<=3.25f && Player && Distance(Player)<=2.35f)
                Threat(attacker,damage,true);
        }

        internal void Threat(MonoBehaviour attacker,float damage,bool contact)
        {
            if(failed || !engaged || !Target || !Player || !attacker || health<=0 ||
                Time.time<immune || Time.deltaTime<=0 || !(damage>0)) return;
            if(Evade(attacker) || !contact) return;
            health=Mathf.Max(0,health-damage);
            immune=Time.time+.6f;
            motion=Vector3.ProjectOnPlane(Here-attacker.transform.position,Vector3.up).normalized*.37f;
            Begin("hurt",.38f,attacker.transform.position);
            Debug.Log($"Milfy hurt: {health:0.#}/{MaxHp}");
        }

        float evadeAt;
        internal void Telegraph(MonoBehaviour attacker,float seconds)
        {
            if(failed || !Target || !attacker || seconds<0 || Distance(attacker)>5 ||
                (Hero-attacker.transform.position).sqrMagnitude>64) return;
            var when=Time.time+Mathf.Max(0,seconds-.16f);
            if(caster && evadeAt<=when) return;
            caster=attacker;
            evadeAt=when;
        }

        void Scan()
        {
            enemy=null;
            float nearest=64;
            var hero=Hero;
            if(!(Static("Units.Creep","AllCreeps") is IEnumerable enemies)) return;
            foreach(var obj in enemies)
            {
                if(!(obj is MonoBehaviour e) || !e) continue;
                float d=(hero-e.transform.position).sqrMagnitude;
                if(d<=nearest && Vulnerable(e)){nearest=d; enemy=e;}
            }

        }

        // One active clip and one pending delivery. Interruptions discard uncommitted
        // frames. A stored object remains queued until the next safe handoff.
        bool Decide(ref Vector3 goal,ref float stop)
        {
            if(failed) return false;
            var now=Time.time;
            if(!Ready){engaged=false; Restore(); action=null; return false;}
            var room=Room;
            if(!room || !room.isActiveAndEnabled || !Fighting(room,out bool fighting))
            {
                engaged=false;
                action=null;
                Restore();
                return false;
            }
            if(Flag(TypeOf("Game"),"pause")) return true;
            if(Input.GetKeyDown(KeyCode.F8)){ request=true; nextDelivery=0; }
            if(fighting) nextHeal=now+4;
            else if(health>0 && health<MaxHp && now>=nextHeal)
            {
                health=Mathf.Min(MaxHp,health+5);
                nextHeal=now+1;
                Debug.Log($"Milfy regen {health:0.#}/{MaxHp}");
            }
            if(Flag(room,"过场中") || Flag(room,"boss死亡演出中") || Flag(Static("Game","Inst"),"禁止主角战斗"))
            {
                engaged=false;
                if(action!="hurt") action=null;
                return false;
            }
            if(fighting!=engaged)
            {
                engaged=fighting;
                enemy=pickup=caster=null;
                delivering=false;
                nextScan=0;
                if(action=="attack" || action=="pickup" || action=="give") action=null;
            }
            if(fighting && now>=nextScan && health>0)
            {
                nextScan=now+.075f;
                Scan();
            }
            if(caster && now>=evadeAt)
            {
                if(fighting && now-evadeAt<.35f && Hostile(caster) && Distance(caster)<3.4f &&
                    Read(caster,"castingSkill") as Component) Threat(caster,8,Distance(caster)<=1.65f);
                caster=null;
            }
            if(action!=null)
            {
                float t=Progress;
                if(action=="hurt" || action=="dodge")
                {
                    float before=Mathf.Clamp01((now-Time.deltaTime-started)/duration);
                    transform.position+=motion*((1-before)*(1-before)-(1-t)*(1-t));
                }
                else if(!committed)
                {
                    if(action=="attack" && t>=.5f)
                    {
                        committed=true;
                        if(fighting && Vulnerable(victim) && Distance(victim)<=2.75f &&
                            (Hero-victim.transform.position).sqrMagnitude<=64)
                        {
                            var name=victim.name;
                            nextScan=0;
                            var dealt=Strike(Player,victim,Here);
                            Debug.Log($"Milfy hit {name} for {dealt:0.#}");
                        }
                    }
                    else if(action=="pickup" && t>=.4f)
                    {
                        committed=true;
                        if(!fighting && !Busy && Cargo.Eligible(pickup,Hero,Here) && Distance(pickup)<.95f)
                            cargo.Store(pickup,Hero,Here);
                        pickup=null;
                    }
                    else if(action=="give" && t>=.78f)
                    {
                        committed=true;
                        if(!fighting && !Busy && !Flag(Player,"isSystemForce") && Distance(Player)<1.6f && !(Read(Player,"castingSkill") as Component))
                        {
                            cargo.Release(Hero+Vector3.ClampMagnitude(Here-Hero,.32f),Player,request);
                            delivering=request=false;
                            nextDelivery=now+1;
                            nextSearch=now+1;
                        }
                    }
                }
                if(t<1) return true;
                action=null;
            }

            if(fighting)
            {
                if(health<=MaxHp*.25f)
                {
                    goal=Hero;
                    stop=.65f;
                    return false;
                }
                if(!Vulnerable(enemy) || (Hero-enemy.transform.position).sqrMagnitude>64) return false;
                goal=enemy.transform.position;
                stop=1.35f;
                if(Distance(enemy)>2.48f) return false;
                if(now>=nextAttack)
                {
                    victim=enemy;
                    Begin("attack",.56f,goal);
                    nextAttack=now+AttackCooldown;
                }
                return true;
            }
            if(Busy || Flag(Player,"isSystemForce")) return false;
            if(!delivering && now>=nextDelivery)
            {
                nextDelivery=now+.5f;
                delivering=cargo.Prepare(Player,request);
                if(!delivering) request=false;
            }
            if(delivering)
            {
                goal=Hero;
                stop=.52f;
                if(Distance(Player)>1.12f) return false;
                if(!(Read(Player,"castingSkill") as Component)) Begin("give",.52f,Hero);
                return true;
            }
            if(cargo.Full) return false;
            if(!Cargo.Eligible(pickup,Hero,Here))
            {
                pickup=null;
                if(now<nextSearch) return false;
                nextSearch=now+.28f;
                pickup=Cargo.Find(Hero,Here);
                if(!pickup) return false;
                Debug.Log("Milfy approaching "+pickup.name);
            }
            goal=pickup.transform.position;
            stop=.14f;
            if(Distance(pickup)>.64f) return false;
            Begin("pickup",.58f,goal);
            return true;
        }

        void Recover()
        {
            float now=Time.unscaledTime;
            if(action!="down")
            {
                Begin("down",4,Target ? Hero : Here);
                started=now;
                Debug.Log("Milfy down");
            }
            float t=Mathf.Clamp01((now-started)/duration);
            if(t<1)
            {
                var visual=GetComponentInChildren<Visual>();
                if(visual)
                {
                    visual.FaceCamera(Camera.main);
                    visual.Show("down",t,left,cargo);
                }
                return;
            }
            health=MaxHp;
            action=null;
            immune=Time.time+1;
            if(!Target || !Player || GameApi.Player()!=Player)
            {
                gameObject.SetActive(false);
                return;
            }
            last=transform.position=Hero;
            lastVelocity=Vector3.zero;
            GetComponentInChildren<Visual>()?.Tick(lastVelocity,lastFacing,elapsed);
            Debug.Log($"Milfy revived {health}/{MaxHp}");
        }
    }
}
