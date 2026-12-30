using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

using static CinderiaMilfy.GameApi;

namespace CinderiaMilfy
{
    internal sealed class Cargo
    {
        static readonly ConditionalWeakTable<MonoBehaviour,object> excluded = new ConditionalWeakTable<MonoBehaviour,object>();
        internal static void NewSpawn(MonoBehaviour item) => excluded.Remove(item);
        internal static void Exclude(MonoBehaviour item) => excluded.GetOrCreateValue(item);
        internal static bool Chest(string s) => s!=null && (s.Contains("箱") || s.Contains("宝藏") ||
            s.IndexOf("chest",StringComparison.OrdinalIgnoreCase)>=0);
        // Exact types: shops, selectable rewards, containers and money also inherit these bases.
        static readonly HashSet<string> ordinary = new HashSet<string>{
            "书","道具","可拾取魔卡","药水","净化圣水","圣水","蛋糕","回血道具","BOSS回血道具","加血上限道具",
            "道具碎片","书页","蜡烛"
        };
        internal static bool Supported(MonoBehaviour o) => o && o.GetType().Namespace=="Rogue.Items" &&
            ordinary.Contains(o.GetType().Name);
        static bool Material(MonoBehaviour o) => TypeOf("Items.物资").IsInstanceOfType(o);
        static IList Registry(bool material) => (IList)(material ?
            Static("Items.物资","所有物资") : Static("Items.可拾取物","所有可拾取物"));

        internal static bool Eligible(MonoBehaviour item,Vector3 player,Vector3 here)
        {
            if(!Supported(item) || !item.isActiveAndEnabled || excluded.TryGetValue(item,out _)) return false;
            var pos=item.transform.position;
            if((player-pos).sqrMagnitude>49 || (player-pos).sqrMagnitude<1f ||
                Mathf.Abs(player.y-pos.y)>.54f) return false;
            for(var t=item.transform;t;t=t.parent)
                if(Chest(t.name) || t.name.Contains("商店")) return false;
            if(Material(item))
                return Read(item,"已捡") is false && !Flag(item,"只表现不结算") &&
                    !Flag(item,"定点抛射中") && Read(item,"目标UI")==null &&
                    !(Read(item,"Target") as Component) && !(Read(item,"target") as Component) &&
                    Read(item,"timer") is float age && age>.55f;
            if(Flag(item,"读档时恢复到背包") || Selected(item) || !(Read(item,"isSelected") is false) || Flag(item,"跳跃中")) return false;
            if(Read(item,"捡过") is bool used) return !used;
            return Read(item,"isPicked") is false;
        }

        internal static MonoBehaviour Find(Vector3 player,Vector3 here)
        {
            MonoBehaviour best=null;
            float distance=36;
            for(int k=0;k<2;k++)
            {
                var list=Registry(k==1);
                if(list==null) continue;
                for(int i=0;i<list.Count;i++)
                {
                    var item=list[i] as MonoBehaviour;
                    if(!Eligible(item,player,here)) continue;
                    var d=(item.transform.position-here).sqrMagnitude;
                    if(d<distance){best=item; distance=d;}
                }
            }
            return best;
        }

        sealed class Entry
        {
            internal MonoBehaviour Item;
            internal string Id,Name;
            internal int Count;
            internal Sprite Icon;
            internal Vector3 Original;
            internal bool Supply;
        }
        readonly List<Entry> inventory=new List<Entry>(20);
        internal bool Full => inventory.Count>=20;
        internal bool Loaded => inventory.Count>0;
        internal int Slots => inventory.Count;
        internal string ItemName(int index) => string.IsNullOrWhiteSpace(inventory[index].Name)
            ? inventory[index].Id : inventory[index].Name.Replace("(Clone)", "");
        internal int Quantity(int index) => inventory[index].Count;
        internal Sprite Icon => Loaded ? inventory[0].Icon : null;
        internal string Label => Loaded ? inventory[0].Name : null;
        internal void Store(MonoBehaviour item,Vector3 hero,Vector3 here)
        {
            StoreOne(item);
            if(!Loaded || !Material(item)) return;
            // Keep native stack instances intact for Hit and save counters.
            var supplies=Registry(true);
            if(supplies==null) return;
            for(int i=supplies.Count-1;i>=0 && inventory.Count<20;i--)
            {
                var other=supplies[i] as MonoBehaviour;
                if(other && other.GetType()==item.GetType() &&
                   (other.transform.position-item.transform.position).sqrMagnitude<.36f &&
                   Eligible(other,hero,here)) StoreOne(other);
            }
            int total=0;
            foreach(var entry in inventory) total+=entry.Count;
            Debug.Log($"Milfy stack {inventory[0].Id} x{total}");
        }

        void StoreOne(MonoBehaviour item)
        {
            if(Full) return;
            bool supply=Material(item);
            var list=Registry(supply);
            if(list==null || !list.Contains(item)) return;
            var icon=Read(item,"图标") as SpriteRenderer;
            if(!icon) icon=item.GetComponentInChildren<SpriteRenderer>();
            var entry=new Entry {
                Item=item, Name=item.name, Original=item.transform.position, Supply=supply,
                Id=Read(Read(item,"card"),"id") as string ?? item.GetType().Name,
                Count=Read(item,"数量") as int? ?? Read(item,"金币") as int? ?? 1,
                Icon=icon ? icon.sprite : null
            };
            inventory.Add(entry);
            // Character.魔卡Save enumerates inactive pickups too. Keep their original
            // positions registered until handoff. Supplies deregister in OnDisable.
            if(supply) list.Remove(item);
            item.gameObject.SetActive(false);
            Debug.Log($"Milfy picked {entry.Name} [{entry.Id}] x{entry.Count}, inventory={inventory.Count}");
        }

        static bool Wanted(MonoBehaviour item,MonoBehaviour hero,bool request)
        {
            if(!item || !hero) return false;
            switch(item.GetType().Name)
            {
                case "道具":
                    return Read(item,"道具已满") is false;
                case "回血道具": case "BOSS回血道具":
                    return request || (Read(hero,"hp") is float hp && Read(hero,"HpMax") is float max && hp<max);
                case "可拾取魔卡":
                    var kind=Read(Read(item,"card"),"kind") as string;
                    return request && kind!=null && (kind!="技能" ||
                        Read(Static("MagicCard_Manager","Inst"),"主动技能已满") is false);
                case "书": case "药水": case "净化圣水": case "圣水": case "蛋糕":
                    return request;
                default: return true;
            }
        }

        internal bool Prepare(MonoBehaviour hero,bool request)
        {
            for(int i=inventory.Count-1;i>=0;i--)
            {
                var item=inventory[i].Item;
                if(!item || item.gameObject.activeSelf) inventory.RemoveAt(i);
            }
            for(int i=0;i<inventory.Count;i++)
            {
                var entry=inventory[i];
                if(!Wanted(entry.Item,hero,request)) continue;
                inventory[i]=inventory[0];
                inventory[0]=entry;
                return true;
            }
            if(request) Debug.Log($"Milfy no eligible delivery, inventory={inventory.Count}");
            return false;
        }

        internal void Release(Vector3? destination=null,MonoBehaviour hero=null,bool request=false)
        {
            while(Loaded)
            {
                var entry=inventory[0];
                var item=entry.Item;
                if(!item || item.gameObject.activeSelf){ inventory.RemoveAt(0); continue; }
                if(destination.HasValue && !Wanted(item,hero,request)) return;
                item.transform.position=destination ?? entry.Original;
                item.gameObject.SetActive(true);
                inventory.RemoveAt(0);
                var list=Registry(entry.Supply);
                if(list!=null && !list.Contains(item)) list.Add(item);
                Debug.Log($"Milfy released {entry.Id}, inventory={inventory.Count}");
                if(!destination.HasValue) continue;
                Exclude(item);
                Give(item,entry.Supply);
                return;
            }
        }
    }
}
