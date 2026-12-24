// Prueba de humo con dos copias reales del juego (ver run.ps1). No se distribuye.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using MinishootCoop;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

[BepInPlugin("gotto.minishoot.coop.smoke", "Coop Smoke", "1.0")]
[BepInDependency("gotto.minishoot.coop")]
public class Smoke : BaseUnityPlugin
{
    private string role;
    private int failures;

    private void Awake()
    {
        role = Environment.GetEnvironmentVariable("COOP_TEST");
        if (string.IsNullOrEmpty(role)) return;
        var home = new GameObject("CoopSmoke") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(home);
        Harmony.CreateAndPatchAll(typeof(CountShots));
        Harmony.CreateAndPatchAll(typeof(CountCoins));
        foreach (var t in new[] { typeof(LogDrop), typeof(LogArrived), typeof(LogSent), typeof(LogReset) }) Harmony.CreateAndPatchAll(t);
        home.AddComponent<Runner>().StartCoroutine(Run());
    }

    private static Peer Other { get { return Coop.Peers.First(p => p.Name != "Bot"); } }

    private class Runner : MonoBehaviour { }

    private static int launched;

    [HarmonyPatch(typeof(PlayerState), "SetCurrency")]
    private static class CountCoins
    {
        static void Postfix(Currency type, int increment)
        {
            if (type == Currency.SuperCrystal) Debug.Log("MONEDA " + increment + " -> " + PlayerState.Currency[type] + " t=" + Time.realtimeSinceStartup.ToString("0.0") + " ajena " + Coop.Applying + " " + new System.Diagnostics.StackTrace(2, false).GetFrames().Take(4).Select(f => f.GetMethod().DeclaringType + "." + f.GetMethod().Name).Aggregate((a, b) => a + " < " + b));
        }
    }

    private static int dropped;
    [HarmonyPatch(typeof(DropManager), "Pop")]
    static class LogDrop
    {
        static void Prefix(Drop.Type type, int nb)
        {
            if (type != Drop.Type.CrystalSuper) return;
            dropped += nb;
            Debug.Log("MONEDA caen " + nb + " t=" + Time.realtimeSinceStartup.ToString("0.0") + " " + new System.Diagnostics.StackTrace(2, false).GetFrames().Take(9).Select(f => f.GetMethod().DeclaringType + "." + f.GetMethod().Name).Aggregate((a, b) => a + " < " + b));
        }
    }

    private static bool Chat(byte type) { return type == (byte)Msg.Ping || type == (byte)Msg.Say || type == (byte)Msg.Emote; }
    [HarmonyPatch(typeof(Coop), "Handle")]
    static class LogArrived { static void Prefix(byte[] data) { if (Chat(data[1])) Debug.Log("CHARLA " + DateTime.Now.ToString("mm:ss.fff") + " llega " + (Msg)data[1] + " de " + data[0] + " bytes " + data.Length + " estado " + GameManager.State + " marcas " + string.Join(",", Talk.Marks.Select(m => m.Key + ":" + m.Value.Pos).ToArray())); } }
    [HarmonyPatch(typeof(Coop), "Pass")]
    static class LogSent { static void Prefix(byte[] frame) { if (Chat(frame[1])) Debug.Log("CHARLA " + DateTime.Now.ToString("mm:ss.fff") + " sale " + (Msg)frame[1] + " " + string.Join(",", Coop.Peers.Select(q => q.Id + " " + q.Synced + " " + q.Greeted).ToArray())); } }
    [HarmonyPatch(typeof(Talk), "Reset")]
    static class LogReset { static void Prefix() { Debug.Log("CHARLA " + DateTime.Now.ToString("mm:ss.fff") + " borra"); } }

    [HarmonyPatch(typeof(Bullet), "Launch")]
    private static class CountShots
    {
        static void Postfix(Bullet __instance, BulletData data)
        {
            if (!__instance.IsPlayerBullet || launched++ > 5) return;
            Debug.Log("DIAG bala " + __instance.name + " t=" + Time.time + " pos " + __instance.transform.position + " vel " + data.Speed + " rango " + data.Range + " mia " + !Coop.Applying);
        }
    }

    // Donde quedo dibujado un boton del menu, en pixeles
    private static Vector2 Where(string text)
    {
        var label = Hud.Instance.Canvas.GetComponentsInChildren<TMPro.TextMeshProUGUI>().First(t => t.text == text);
        return Hud.Instance.Canvas.worldCamera.WorldToScreenPoint(label.transform.position);
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (!ok) failures++;
        Logger.LogMessage((ok ? "PASS " : "FAIL ") + name + " " + detail);
        Debug.Log("CHARLA " + DateTime.Now.ToString("mm:ss.fff") + (ok ? " PASS " : " FAIL ") + name);
    }

    private IEnumerator Until(string name, float seconds, Func<bool> condition)
    {
        float end = Time.realtimeSinceStartup + seconds;
        while (!condition() && Time.realtimeSinceStartup < end) yield return null;
        Check(name, condition());
    }

    private static float Lag(Enemy enemy, World.NetEnemy net)
    {
        if (net.Track.Empty) return 0f;
        Vector2 p; float angle;
        net.Track.Now(net.Owner.Clock, out p, out angle);
        return Vector2.Distance(enemy.transform.position, p);
    }

    private static void SetHealth(float times)
    {
        ((BepInEx.Configuration.ConfigEntry<float>)AccessTools.Field(typeof(Menu), "enemyHealth").GetValue(null)).Value = times;
        ((BepInEx.Configuration.ConfigEntry<bool>)AccessTools.Field(typeof(Menu), "autoHealth").GetValue(null)).Value = false;
        Coop.Instance.SendHealth();
    }

    /// Reloj comun a las dos copias, que corren en la misma PC
    private static double Clock { get { return (DateTime.UtcNow - DateTime.UtcNow.Date).TotalSeconds; } }

    // Con las camaras y no con la ventana: asi tambien sale sin ventana
    private static void Shot(string name)
    {
        int w = 1600, h = 1600 * Screen.height / Screen.width; // la proporcion de la pantalla: con ella se ubican los carteles
        var picture = new RenderTexture(w, h, 24);
        foreach (Camera c in Camera.allCameras.Where(x => x.targetTexture == null).OrderBy(x => x.depth)) { c.targetTexture = picture; c.Render(); c.targetTexture = null; }
        RenderTexture.active = picture;
        var copy = new Texture2D(w, h, TextureFormat.RGB24, false);
        copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        RenderTexture.active = null;
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), name + ".png"), ImageConversion.EncodeToPNG(copy));
        Destroy(copy); Destroy(picture);
    }

    // Lo de la 0.3.0: items, jefes, enemigos lejanos, nave animada y vida configurable
    private IEnumerator News(bool host)
    {
        string only = Environment.GetEnvironmentVariable("COOP_ONLY");
        if (only == "items") goto items;
        if (only == "tiendas" || only == "cuevas") { yield return Shops(host); yield break; }
        if (only == "embestida") { yield return Charge(host); yield break; }
        if (only == "monedas") { yield return Purse(host); yield break; }
        if (only == "carreras") { yield return Race(host); yield break; }
        if (only == "escenas") { yield return OneOffs(host); yield break; }
        if (only == "cuatro") { yield return Four(host); yield break; }
        if (only == "charla") { yield return Company(host); yield break; }
        if (only == "fps") { yield return Smooth(host); yield break; }
        if (only == "galas") { yield return Dressed(host); yield break; }
        if (only == "arbol") { yield return Tree(host); yield break; }
        if (only == "jefe") goto jefe;
        // nave: el host maniobra y el invitado ve la animacion y las estelas
        Player.Instance.SetPos(new Vector2(53f, host ? 7f : 4f), Vector2.up);
        yield return new WaitForSecondsRealtime(2f);
        var states = new HashSet<int>(); var effects = new HashSet<string>();
        int frames = 0;
        for (float begin = Time.realtimeSinceStartup; Time.realtimeSinceStartup < begin + 5f;)
        {
            if (host) InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(new[] { Key.W, Key.D, Key.S, Key.A }[(int)(Time.realtimeSinceStartup * 2.5f) % 4]));
            GameObject copy = GameObject.Find("CoopPartner");
            if (copy != null)
            {
                states.Add(copy.GetComponentInChildren<Animator>().GetCurrentAnimatorStateInfo(0).shortNameHash);
                foreach (ParticleSystem p in copy.GetComponentsInChildren<ParticleSystem>()) if (p.isEmitting) effects.Add(p.name);
                foreach (TrailRenderer p in copy.GetComponentsInChildren<TrailRenderer>()) if (p.emitting) effects.Add(p.name);
                if (++frames == 60) Shot(role + "-maniobra");
            }
            yield return null;
        }
        if (host) InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
        Logger.LogMessage("nave: estados " + states.Count + " efectos " + string.Join(", ", effects.ToArray()));
        if (!host) { Check("nave animada", states.Count >= 2, states.Count.ToString()); Check("nave con estelas", effects.Count > 0); }

        // vida
        if (host) SetHealth(2f);
        yield return new WaitForSecondsRealtime(1f);
        Check("vida x2", Coop.EnemyHealth == 2f, Coop.EnemyHealth.ToString());
        Enemy tough = FirstEnemy();
        float before = tough.Destroyable.HpCurr;
        if (!host) { yield return new WaitForSecondsRealtime(0.5f); tough.Destroyable.GetDamaged(2f); }
        yield return new WaitForSecondsRealtime(1f);
        Check("aguanta el doble", Mathf.Abs(before - tough.Destroyable.HpCurr - 1f) < 0.05f, before + " -> " + tough.Destroyable.HpCurr);
        var clamped = World.All<Enemy>(LocationManager.Current).Where(e => (bool)AccessTools.Field(typeof(Destroyable), "clampDamage").GetValue(e.Destroyable)).Select(e => e.name).Distinct().ToArray();
        Logger.LogMessage("enemigos de dano fijo: " + string.Join(", ", clamped));
        if (host) SetHealth(1f);

        // enemigos lejos: el invitado pelea solo; la copia apagada del host tiene que estar en el mismo lugar
        Enemy far = World.All<EncounterOpen>(LocationManager.Current).SelectMany(e => e.GetComponentsInChildren<Enemy>(true))
            .Where(e => !e.Destroyable.IsDestroyed && e.AIFollow != null && !e.AISneak && e.Size == 1 && Vector2.Distance(e.AIRestorable.PositionOrigin, new Vector2(53f, 7f)) > 120f)
            .OrderBy(e => e.name + e.AIRestorable.PositionOrigin).First();
        if (!host) { CameraManager.StopStick(); Player.Instance.SetPos(far.AIRestorable.PositionOrigin + new Vector2(6f, -4f), Vector2.up); }
        yield return new WaitForSecondsRealtime(4f);
        if (host) Logger.LogMessage("lejano encendido aca: " + far.gameObject.activeInHierarchy);
        for (int i = 0; i < 6; i++)
        {
            Debug.Log("LEJOS " + Clock.ToString("0.000") + " " + far.name + " " + (Vector2)far.transform.position + " origen " + far.AIRestorable.PositionOrigin);
            yield return new WaitForSecondsRealtime(0.3f);
        }
        if (host) Check("enemigo lejano sigue al otro", World.Find(far).Puppet && Lag(far, World.Find(far)) < 1f);
        if (host) Coop.Instance.TeleportToPartner();
        yield return new WaitForSecondsRealtime(2f);
        Check("al llegar esta donde el otro lo ve", far.Destroyable.IsDestroyed || far.gameObject.activeInHierarchy);
        Debug.Log("LLEGA " + Clock.ToString("0.000") + " " + (Vector2)far.transform.position);

        if (only == "nuevo") yield break;
        items:
        var lore = World.All<LorePickup>(LocationManager.Current).Where(p => p.Buyable == null || !p.Buyable.IsForSale).Where(p => !p.Owned).OrderBy(p => p.name).First();
        var heart = World.All<StatsPickup>(LocationManager.Current).Where(p => p.StatsId == Stats.Hp && !p.Owned && (p.Buyable == null || !p.Buyable.IsForSale)).OrderBy(p => p.name).Take(2).ToArray();
        var scarab = World.All<ScarabPickup>(LocationManager.Current).Where(p => !p.Owned).OrderBy(p => p.name).First();
        yield return Item(host, "corazon de uno", heart[0], false, () => PlayerState.StatsLevel[Stats.Hp]);
        yield return Item(host, "tableta a la vez", lore, true, () => PlayerState.Currency[Currency.Lore]);
        yield return Item(host, "corazon a la vez", heart[1], true, () => PlayerState.StatsLevel[Stats.Hp]);
        // escarabajo escondido: lo agarra el host, el invitado nunca lo destapo
        CameraManager.StopStick();
        Player.Instance.SetPos((Vector2)scarab.transform.position + new Vector2(host ? 4f : -4f, 0f), Vector2.up);
        yield return new WaitForSecondsRealtime(3f);
        int caught = PlayerState.Currency[Currency.Scarab];
        if (host) { Private.Catch(scarab); scarab.Collect(); }
        yield return new WaitForSecondsRealtime(8f);
        Check("escarabajo", PlayerState.Currency[Currency.Scarab] == caught + 1 && Player.Instance.Active && !scarab.gameObject.activeSelf, caught + " -> " + PlayerState.Currency[Currency.Scarab]);
        if (only == "items") yield break;
        jefe:

        // mazmorra entera: el invitado lejos cuando arranca el jefe, pelea, muerte y calavera
        CameraManager.StopStick();
        if (host)
        {
            yield return GameManager.Instance.StartCoroutine(GameManager.Instance.LoadLocation("Dungeon1"));
            Location dungeon = LocationManager.AllLocationsLoaded["Dungeon1"];
            Vector2 center = World.All<EncounterClose>(dungeon).First(e => HasBigBoss(e)).transform.position;
            Player.Instance.SetPos(center + Vector2.down * 45f, Vector2.up);
            LocationManager.SetLocation("Dungeon1", false);
        }
        else { yield return new WaitForSecondsRealtime(6f); Coop.Instance.TeleportToPartner(); }
        yield return Until("los dos en la mazmorra", 30, () => LocationManager.Current.Id == "Dungeon1" && Coop.PartnerHere);
        EncounterClose den = World.All<EncounterClose>(LocationManager.Current).First(e => HasBigBoss(e));
        Boss boss = den.GetComponentInChildren<Boss>(true);
        yield return new WaitForSecondsRealtime(4f);
        if (host) { den.gameObject.SetActive(true); Player.Instance.SetPos(den.Collider.bounds.center, Vector2.up); }
        yield return Until("jefe en los dos", 10, () => EncounterClose.Current == den);
        float entrance = Time.realtimeSinceStartup;
        yield return new WaitForSecondsRealtime(4f);
        Shot(role + "-jefe");
        yield return Until("jefe peleando", 25, () => den.IsRunning);
        entrance = Time.realtimeSinceStartup - entrance;
        Check("entrada completa del jefe", entrance > 6f, entrance.ToString("0.0") + " s");
        yield return new WaitForSecondsRealtime(3f);
        var dot = System.Globalization.CultureInfo.InvariantCulture;
        for (float end = Time.realtimeSinceStartup + 15f; Time.realtimeSinceStartup < end;)
        {
            yield return new WaitForEndOfFrame(); // lo que se dibuja
            Debug.Log("JEFE " + Clock.ToString("0.000", dot) + " " + boss.transform.position.x.ToString("0.000", dot) + " " + boss.transform.position.y.ToString("0.000", dot));
            yield return null;
        }
        for (float end = Time.realtimeSinceStartup + 40f; Time.realtimeSinceStartup < end && !boss.Destroyable.IsDestroyed;)
        {
            if (host && !boss.Destroyable.Invincible) boss.Destroyable.GetDamaged(boss.Destroyable.HpMax * 0.2f);
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Check("jefe muerto en los dos", boss.Destroyable.IsDestroyed);
        yield return Until("termina la pelea", 40, () => EncounterClose.Current == null && Player.Instance.Active);
        CrystalBoss skull = World.All<CrystalBoss>(LocationManager.Current).First();
        if (host) yield return new WaitForSecondsRealtime(6f); // el juego deja agarrarla recien 1,5 s despues, y el invitado ya tiene que estar ocupado
        // el invitado esta ocupado cuando el host la agarra y recien despues puede seguirlo
        if (host) Player.Instance.SetPos(skull.transform.position, Vector2.up);
        else
        {
            // Una escena que termina recien ahora lo volveria a activar: se lo mantiene ocupado
            int woke = 0;
            for (float end = Time.realtimeSinceStartup + 20f; Time.realtimeSinceStartup < end; )
            {
                if (Player.Instance.Active) { woke++; Logger.LogMessage("jefe: el invitado se activo a los " + (20f - end + Time.realtimeSinceStartup).ToString("0.0") + " s"); Player.Instance.SetActive(false); }
                yield return null;
            }
            Check("sigue adentro mientras tanto", LocationManager.Current.Id == "Dungeon1", "se activo " + woke);
            Player.Instance.SetActive(true);
        }
        bool saw = false;
        for (float end = Time.realtimeSinceStartup + 30f; Time.realtimeSinceStartup < end && LocationManager.Current.Id == "Dungeon1";)
        {
            if (!saw && !Player.Instance.Active && skull.transform.localScale.x > 1.1f) { saw = true; yield return new WaitForSecondsRealtime(1.5f); Shot(role + "-calavera"); }
            yield return null;
        }
        Check("ve la calavera", saw);
        yield return Until("sale de la mazmorra", 5, () => LocationManager.Current.Id == "Overworld");
        yield return new WaitForSecondsRealtime(5f);
        Shot(role + "-purificada");
        yield return Until("vuelve a jugar despues", 45, () => Player.Instance.Active && Coop.PartnerHere);
        if (host) yield return new WaitForSecondsRealtime(25f); // el invitado salio despues: que lo encuentre
        yield return new WaitForSecondsRealtime(5f); // sin irse antes que el otro lo vea
        Check("mazmorra purificada", WorldState.Get(skull.name));
    }

    private static Dictionary<string, int> Totals()
    {
        var t = PlayerState.StatsLevel.ToDictionary(p => "stat " + p.Key, p => p.Value);
        foreach (var p in PlayerState.Modules) t["modulo " + p.Key] = p.Value ? 1 : 0;
        foreach (var p in PlayerState.Map) t["mapa " + p.Key] = p.Value == MapRegionState.Locked ? 0 : 1;
        foreach (var p in PlayerState.UniqueKeys) t["llave " + p.Key] = p.Value ? 1 : 0;
        t["tabletas"] = PlayerState.Currency[Currency.Lore];
        return t;
    }

    // Los triangulos que embisten: el invitado entra primero al encuentro y queda como blanco del host.
    private IEnumerator Charge(bool host)
    {
        EncounterClose arena = World.All<EncounterClose>(LocationManager.Current).OrderBy(e => e.name)
            .First(e => e.GetComponentInChildren<AICharge>(true) != null);
        Vector2 middle = arena.transform.position;
        GameSettings.Invincibility = true;
        CameraManager.StopStick();
        if (host) yield return new WaitForSecondsRealtime(4f);
        Player.Instance.SetPos(middle + new Vector2(host ? 2f : -2f, 0f), Vector2.up);
        yield return new WaitForSecondsRealtime(0.5f);
        if (EncounterClose.Current == null) arena.Begin();
        Logger.LogMessage("embestida en " + arena.name + " " + middle);
        float aim = 0f, fastest = 0f, limit = 0f;
        var last = new Dictionary<AICharge, Vector2>();
        AICharge[] all = World.All<AICharge>(LocationManager.Current).ToArray();
        int seen = 0, atPartner = 0;
        for (float end = Time.realtimeSinceStartup + 25f; Time.realtimeSinceStartup < end;)
        {
            yield return new WaitForFixedUpdate();
            // los triangulos vienen en una oleada posterior
            if (host) foreach (Enemy e in arena.GetComponentsInChildren<Enemy>())
                if (e.GetComponent<AICharge>() == null && !e.Destroyable.IsDestroyed) e.Destroyable.GetDamaged(999f);
            foreach (AICharge c in all)
            {
                if (!c.isActiveAndEnabled || !c.Activated) continue;
                Movable m = c.GetComponent<Movable>();
                limit = Mathf.Max(limit, m.BaseMove.speedMax * m.SpeedCoef);
                if (!m.Activated || World.IsPuppet(c.GetComponent<Enemy>())) continue;
                seen++;
                if (PartnerIsCloser(c.transform.position)) atPartner++;
                aim = Mathf.Max(aim, m.Direction.magnitude);
                fastest = Mathf.Max(fastest, m.Rigid.velocity.magnitude);
            }
        }
        string what = "direccion " + aim.ToString("0.00") + " velocidad " + fastest.ToString("0.0") + " de " + limit.ToString("0.0") + ", muestras " + seen + ", contra el otro " + atPartner;
        if (host) Check("embestida a velocidad normal", seen > 0 && atPartner > 0 && aim < 1.01f, what);
        else Logger.LogMessage("embestida vista por el invitado: " + what);
    }

    private static readonly MethodBase partnerIsCloser = typeof(World).Assembly.GetTypes().Select(t => AccessTools.Method(t, "PartnerIsCloser")).First(m => m != null);
    private static bool PartnerIsCloser(Vector3 from) { return (bool)partnerIsCloser.Invoke(null, new object[] { from }); }

    // Un golpe, y compras en todas las tiendas.
    private IEnumerator Shops(bool host)
    {
        CameraManager.StopStick();
        Player.Instance.SetPos(Player.Position + new Vector3(host ? 6f : -6f, 0f), Vector2.up);
        yield return new WaitForSecondsRealtime(1f);
        GameSettings.SetInvincibility(false);
        float hp = Player.Instance.Destroyable.HpCurr, slowest = 1f;
        Player.Instance.Destroyable.GetDamaged(1f, "", default(Vector2), true, true);
        for (float end = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < end;) { slowest = Mathf.Min(slowest, SGTime.SlowMotionScale); yield return null; }
        Check("un golpe no frena el juego", Player.Instance.Destroyable.HpCurr < hp && slowest == 1f, "vida " + hp + ">" + Player.Instance.Destroyable.HpCurr + " velocidad minima " + slowest);

        GameSettings.SetInvincibility(true);

        if (Environment.GetEnvironmentVariable("COOP_ONLY") == "cuevas")
        {
            if (host)
            {
                Player.Instance.SetPos(World.All<NpcInteraction>(LocationManager.AllLocationsLoaded["Cave"]).First(n => n.name == "MercantJar").transform.position + Vector3.down * 3f, Vector2.up);
                LocationManager.SetLocation("Cave", false);
            }
            else { yield return new WaitForSecondsRealtime(3f); Coop.Instance.TeleportToPartner(); }
            yield return Until("los dos en las cuevas", 20, () => LocationManager.Current.Id == "Cave" && Coop.PartnerHere);
            yield return new WaitForSecondsRealtime(2f);
        }
        var npcs = World.All<NpcInteraction>(LocationManager.Current).OrderBy(n => n.name).ToArray();
        Func<NpcInteraction, string, object> get = (n, f) => AccessTools.Field(typeof(NpcInteraction), f).GetValue(n);
        foreach (var n in npcs) Logger.LogMessage("npc " + n.name + " " + get(n, "interaction") + " " + get(n, "itemType") + " " + get(n, "currency") + " vende " + string.Join(", ", ((Pickup[])get(n, "pickups")).Select(p => p.name).ToArray()));
        Logger.LogMessage("mejoras en el mundo: " + string.Join(", ", World.All<StatsPickup>(LocationManager.Current).Select(p => p.StatsId + ":" + p.Level).Distinct().OrderBy(x => x).ToArray()));
        var shops = npcs.Where(n => ((Pickup[])get(n, "pickups")).Any(p => p.Buyable != null && p.Buyable.IsForSale)).ToArray();
        PlayerState.Currency[Currency.SuperCrystal] = 100000;
        for (int i = 0; i < shops.Length; i++)
        {
            NpcInteraction shop = shops[i];
            var paid = (Currency)get(shop, "currency");
            if (paid != Currency.SuperCrystal) PlayerState.Currency[paid] = 1000;
            Pickup item = ((Pickup[])get(shop, "pickups")).First(p => !p.Owned && !p.Buyable.IsLocked());
            CameraManager.StopStick();
            Player.Instance.SetPos((Vector2)item.transform.position + new Vector2(host ? 1f : -1f, -2f), Vector2.up);
            var before = Totals();
            int money = PlayerState.Currency[paid];
            yield return new WaitForSecondsRealtime(3f);
            // uno, el otro, los dos a la vez
            bool both = i % 3 == 2, buyer = both || (i % 3 == 0) == host;
            if (both) yield return SameInstant();
            if (buyer)
            {
                AccessTools.Field(typeof(NpcInteraction), "currentBuyable").SetValue(shop, item.Buyable);
                AccessTools.Method(typeof(NpcInteraction), "TryTrade").Invoke(shop, null);
            }
            yield return new WaitForSecondsRealtime(both ? 7f : 9f);
            if (UIManager.TextMessage.IsOpen) AccessTools.Method(typeof(TextMessage), "Close").Invoke(UIManager.TextMessage, null);
            if (UIManager.Map.IsOpen) UIManager.Map.Close();
            yield return new WaitForSecondsRealtime(1f);
            var after = Totals();
            string changed = string.Join(", ", after.Where(p => p.Value != before[p.Key] && !(p.Key == "tabletas" && paid == Currency.Lore)).Select(p => p.Key + " " + before[p.Key] + ">" + p.Value).ToArray());
            int gained = after.Where(p => !(p.Key == "tabletas" && paid == Currency.Lore)).Sum(p => p.Value - before[p.Key]), spent = money - PlayerState.Currency[paid];
            Check("tienda " + shop.name + (both ? " a la vez" : buyer ? " compro yo" : " compra el otro"), gained == 1 && item.Owned && spent == item.Buyable.Price && Player.Instance.Active,
                item.name + " [" + changed + "] pago " + spent + " de " + item.Buyable.Price);
            // y el mismo articulo no se puede volver a comprar
            var again = Totals();
            AccessTools.Field(typeof(NpcInteraction), "currentBuyable").SetValue(shop, item.Buyable);
            AccessTools.Method(typeof(NpcInteraction), "TryTrade").Invoke(shop, null);
            yield return new WaitForSecondsRealtime(0.5f);
            Check("  no se repite", Totals().All(p => p.Value == again[p.Key]) && Player.Instance.Active);
        }
        NpcInteraction reader = npcs.FirstOrDefault(n => (ItemType)get(n, "itemType") == ItemType.LoreTablet);
        if (reader == null || LocationManager.Current.Id != "Overworld") yield break;
        PlayerState.Currency[Currency.Lore] = 1;
        WorldState.State["LorePickup1"] = true;
        yield return new WaitForSecondsRealtime(1f);
        yield return SameInstant();
        AccessTools.Method(typeof(NpcInteraction), "TryTrade").Invoke(reader, null);
        yield return new WaitForSecondsRealtime(9f);
        Check("tableta entregada a la vez", PlayerState.Currency[Currency.Lore] == 0 && WorldState.TotalTabletGiven == 1, "quedan " + PlayerState.Currency[Currency.Lore] + ", entregadas " + WorldState.TotalTabletGiven);
    }

    // Botin de vasijas: juntos, peleandoselo, y con uno lejos
    private IEnumerator Purse(bool host)
    {
        Jar[] jars = World.All<Jar>(LocationManager.Current).Where(j => j.DropType == Jar.JarDrop.SuperGem && !j.Destroyable.IsDestroyed).OrderBy(j => j.name).Take(3).ToArray();
        Check("hay vasijas", jars.Length == 3);
        for (int i = 0; i < jars.Length; i++)
        {
            Jar jar = jars[i];
            int before = PlayerState.Currency[Currency.SuperCrystal], expected = (jar.Size - 1) * 2;
            int fell = dropped;
            Vector2 at = jar.transform.position;
            bool far = i == 1 && !host;
            CameraManager.StopStick();
            Player.Instance.SetPos(at + (far ? new Vector2(0f, -45f) : new Vector2(host ? 1.2f : -1.2f, 0f)), Vector2.up);
            yield return new WaitForSecondsRealtime(2f);
            for (Transform t = jar.transform; host && t != null; t = t.parent) t.gameObject.SetActive(true);
            if (host) { jar.Destroyable.Invincible = false; jar.Destroyable.GetDestroyed(); }
            for (float end = Time.realtimeSinceStartup + 10f; Time.realtimeSinceStartup < end;)
            {
                // cada uno va atras de las que ve
                Drop near = far ? null : FindObjectsOfType<Drop>().Where(d => (Drop.Type)AccessTools.Field(typeof(Drop), "type").GetValue(d) == Drop.Type.CrystalSuper && !d.enabled).OrderBy(d => (d.transform.position - Player.Position).sqrMagnitude).FirstOrDefault();
                if (near != null && Time.realtimeSinceStartup > end - 6.5f) Player.Instance.SetPos(near.transform.position, Vector2.up);
                yield return null;
            }
            int got = PlayerState.Currency[Currency.SuperCrystal] - before;
            expected = Math.Max(expected, dropped - fell); // un enemigo grande que muere cerca tambien suelta
            Check("monedas " + (i == 1 ? "con uno lejos" : "los dos juntos"), got == expected, "+" + got + " de " + expected);
        }
        int purse = PlayerState.Currency[Currency.SuperCrystal], hearts = PlayerState.StatsLevel[Stats.Hp];
        if (!host) { PlayerState.Currency[Currency.SuperCrystal] += 17; PlayerState.StatsLevel[Stats.Hp]++; }
        yield return new WaitForSecondsRealtime(host ? 8f : 3f);
        Check("se corrige solo", PlayerState.Currency[Currency.SuperCrystal] == purse && PlayerState.StatsLevel[Stats.Hp] == hearts, "monedas " + PlayerState.Currency[Currency.SuperCrystal] + " de " + purse + ", corazones " + PlayerState.StatsLevel[Stats.Hp] + " de " + hearts + ", conectado " + Coop.PartnerHere + ", activo " + Player.Instance.Active + ", items " + string.Join(" ", WorldState.State.Where(p => p.Value && (p.Key.Contains("Hp") || p.Key.Contains("Energy") || p.Key.Contains("BulletNumber"))).Select(p => p.Key).ToArray()) + ", balas " + PlayerState.StatsLevel[Stats.BulletNumber] + " estado " + GameManager.InGame);
    }

    // Todas las carreras: larga uno, el otro va con el, y gana el que NO la largo
    private IEnumerator Race(bool host)
    {
        Logger.LogMessage("mapas: " + string.Join(", ", LocationManager.AllLocationsLoaded.Select(l => l.Key + " espiritus " + World.All<NpcTiny>(l.Value).Count() + " antorchas " + World.All<RaceManager>(l.Value).Count()).ToArray()));
        AccessTools.Property(typeof(DebugTool), "GodModOn").SetValue(null, true, null); // sin caerse al agua
        string place = Environment.GetEnvironmentVariable("COOP_PLACE");
        if (host)
        {
            if (!LocationManager.AllLocationsLoaded.ContainsKey(place)) yield return GameManager.Instance.StartCoroutine(GameManager.Instance.LoadLocation(place));
            Location there = LocationManager.AllLocationsLoaded[place];
            MiniBehaviour first = World.All<NpcTiny>(there).Cast<MiniBehaviour>().Concat(World.All<RaceManager>(there).Cast<MiniBehaviour>()).First();
            CameraManager.StopStick();
            Player.Instance.SetPos(first.transform.position + Vector3.down * 3f, Vector2.up);
            LocationManager.SetLocation(place, false);
        }
        else { yield return new WaitForSecondsRealtime(5f); Coop.Instance.TeleportToPartner(); }
        yield return Until("los dos en " + place, 30, () => LocationManager.Current.Id == place && Coop.PartnerHere);
        yield return new WaitForSecondsRealtime(2f);
        yield return Spirits(host);
        RaceManager[] races = World.All<RaceManager>(LocationManager.Current).OrderBy(r => r.name).ToArray();
        Logger.LogMessage("carreras: " + string.Join(", ", races.Select(r => r.name + "->" + (r.Target == null ? "nada" : r.Target.name + " " + r.Target.GetType().Name)).ToArray()));
        for (int i = 0; i < races.Length; i++)
        {
            RaceManager race = races[i];
            RaceCheckpoint[] marks = race.GetComponentsInChildren<RaceCheckpoint>(true);
            RaceCheckpoint start = marks.First(m => m.IsStartCheckpoint);
            // El puente de la arena se vuelve a cerrar: esa carrera no queda hecha
            bool repeats = race.Target is BridgeLocked && (bool)AccessTools.Field(typeof(BridgeLocked), "nonPermanent").GetValue(race.Target);
            bool starter = (i % 2 == 0) == host;
            Vector2 line = start.transform.position;
            CameraManager.StopStick();
            Player.Instance.SetPos(line + new Vector2(starter ? 6f : 20f, 6f), Vector2.up);
            yield return new WaitForSecondsRealtime(2.5f);
            if (race.Running) AccessTools.Method(typeof(RaceManager), "StopRace").Invoke(race, new object[] { false });
            yield return new WaitForSecondsRealtime(1f);
            Logger.LogMessage("carreras: antes de largar activo " + Player.Instance.Active + " a " + Vector2.Distance(Player.Position, line).ToString("0.0") + ", encuentro " + EncounterClose.Current + ", ve al otro " + Other.Here + ", pozo " + Player.Instance.SurfaceHandler.Hole.IsOvering);
            if (starter) { Player.Instance.SetPos(line, Vector2.up); Touch(start); }
            yield return Until(race.name + " corre en los dos", 3, () => race.Running);
            yield return null;
            if (!starter) Check(race.name + " largan juntos", Vector2.Distance(Player.Position, line) < 6f, Vector2.Distance(Player.Position, line).ToString("0.0"));
            yield return new WaitForSecondsRealtime(1f);
            // cada uno prende las suyas: las del otro no cuentan
            if (starter) Touch(marks.First(m => !m.IsStartCheckpoint));
            yield return new WaitForSecondsRealtime(0.5f);
            if (!starter)
            {
                Check(race.name + " cada uno sus antorchas", marks.Count(m => m.Activated) == 1);
                foreach (RaceCheckpoint m in marks.Where(m => !m.Activated).ToArray()) Touch(m);
            }
            yield return Until(race.name + " termina para los dos", 3, () => !race.Running && (repeats || race.Completed));
            yield return Until(race.name + " abre", 15, () => repeats ? race.Target.GetComponentsInChildren<Collider2D>().Any(t => t.enabled) || race.Target.GetComponentsInChildren<BridgeTile>().Any(t => t.transform.localScale.x > 0.9f) : race.Target.Unlocked);
            yield return new WaitForSecondsRealtime(1f);
            for (float t = 0f; t < 30f && !Player.Instance.Active; t += 2f)
            {
                var trip = DG.Tweening.DOTween.TweensById("CameraTweenTraveling");
                Logger.LogMessage("carreras: escena a los " + t + " s, camara " + (Vector2)CameraManager.Instance.transform.position + " puente " + (Vector2)race.Target.transform.position + " nave " + (Vector2)Player.Position + " tween " + (trip == null ? "no" : DG.Tweening.TweenExtensions.Elapsed(trip[0]).ToString("0.0") + "/" + DG.Tweening.TweenExtensions.Duration(trip[0]).ToString("0.0")) + " velocidad " + FxData.Traveling.Speed);
                yield return new WaitForSecondsRealtime(2f);
            }
            yield return Until(race.name + " vuelve a jugar", 15, () => Player.Instance.Active && CameraManager.Instance.enabled && Time.timeScale == 1f);
            Logger.LogMessage("carreras: activo " + Player.Instance.Active + " camara " + CameraManager.Instance.enabled + " tiempo " + Time.timeScale + " fantasma " + Ghost.Down + " pausa " + PauseManager.IsPaused + " estado " + GameManager.State + " repite " + repeats);
            if (!repeats) Check(race.name + " queda hecha", race.Completed && race.Target.Unlocked && marks.All(m => m.Activated));
        }
    }

    // Mecanicas que el juego corre solo para el que las dispara
    private IEnumerator OneOffs(bool host)
    {
        Location here = LocationManager.Current;
        // aturdir: el invitado al enemigo del host
        Enemy enemy = FirstEnemy();
        Player.Instance.SetPos(enemy.AIRestorable.PositionOrigin + new Vector2(host ? -6f : 6f, -5f), Vector2.up);
        yield return Until("enemigo activo", 10, () => enemy.Active);
        yield return new WaitForSecondsRealtime(2f);
        if (!host) enemy.Status.StunStart(4f);
        yield return Until("aturdido en los dos", 3, () => enemy.Status.Stunned);

        // banderas personales y la que se apaga
        if (host) { WorldState.Set("CreditSeen", true); WorldState.Set("CoopOtra", true); }
        yield return Until("bandera comun", 4, () => WorldState.Get("CoopOtra"));
        Check("los creditos los ve cada uno", WorldState.Get("CreditSeen") == host);
        if (host) WorldState.State["CreditSeen"] = false;

        // emboscada: la despierta el host
        EncounterHidden ambush = World.All<EncounterHidden>(here).Where(e => !e.Unlocked && !(bool)AccessTools.Field(typeof(EncounterHidden), "isUnlockable").GetValue(e)
            && (MapObjective)AccessTools.Field(typeof(EncounterHidden), "objectiveDone").GetValue(e) == MapObjective.None).OrderBy(e => e.name + (Vector2)e.transform.position).FirstOrDefault();
        if (ambush != null)
        {
            var box = (BoxCollider2D)AccessTools.Field(typeof(EncounterHidden), "coll").GetValue(ambush);
            Func<bool> running = () => (bool)AccessTools.Field(typeof(EncounterHidden), "isRunning").GetValue(ambush);
            CameraManager.StopStick();
            Player.Instance.SetPos((Vector2)box.bounds.center + new Vector2(host ? 0f : box.bounds.extents.x + 3f, host ? 40f : 0f), Vector2.up);
            yield return new WaitForSecondsRealtime(2f);
            bool early = running();
            if (host) { AccessTools.Field(typeof(EncounterHidden), "spawnChance").SetValue(ambush, 1f); Player.Instance.SetPos(box.bounds.center, Vector2.up); }
            bool ran = false;
            for (float end = Time.realtimeSinceStartup + 7f; Time.realtimeSinceStartup < end;) { ran |= running(); yield return null; } // sin irse antes que el otro
            Check("emboscada en los dos " + ambush.name, ran && !(early && !host), early ? "ya corria" : "");
            foreach (Enemy e in ambush.GetComponentsInChildren<Enemy>(true))
                Logger.LogMessage("carreras: " + e.name + " encendido " + e.gameObject.activeInHierarchy + " muerto " + e.Destroyable.IsDestroyed + " de otro " + World.IsPuppet(e) + " a " + Vector2.Distance(e.transform.position, Player.Position).ToString("0.0") + " en vista " + SGExtCameraOrtho.Include(CameraManager.Camera, e.transform, e.Size) + " id " + World.Find(e).Id);
        }
        // dos botones de un grupo, uno cada uno, en el mismo instante
        Unlocker[] group = LocationManager.AllLocationsLoaded.Values.SelectMany(l => World.All<Unlocker>(l)).Where(u => u.Target != null && !u.Target.Unlocked && (KeyUse)Private.ButtonKey.GetValue(u) == KeyUse.None)
            .Select(u => ((Unlocker[])AccessTools.Field(typeof(Unlocker), "group").GetValue(u)).ToArray()).Where(g => g.Length == 2).OrderBy(g => g[0].name).FirstOrDefault();
        Logger.LogMessage("carreras: grupo de botones " + (group == null ? "no hay" : group[0].name + " + " + group[1].name));
        if (group != null)
        {
            Unlocker[] both = group.OrderBy(u => u.name + (Vector2)u.transform.position).ToArray();
            yield return SameInstant();
            AccessTools.Method(typeof(Unlocker), "OnTriggerEnter2D").Invoke(both[host ? 0 : 1], new object[] { Player.Instance.ColliderHit });
            yield return Until("puerta de dos botones a la vez", 22, () => both[0].Target.Unlocked);
        }
        // derrumbe de la ultima mazmorra
        WorldState.State["FinalBossBeaten"] = true;
        Dungeon5Destruction fall = World.All<Dungeon5Destruction>(here).First();
        CameraManager.StopStick();
        Player.Instance.SetPos(new Vector2(53f, host ? 7f : 4f), Vector2.up);
        yield return new WaitForSecondsRealtime(2f);
        yield return Until("libre antes del derrumbe", 15, () => Player.Instance.Active);
        yield return new WaitForSecondsRealtime(1.5f);
        Logger.LogMessage("carreras: antes del derrumbe activo " + Player.Instance.Active + " pausa " + PauseManager.IsPaused + " fantasma " + Ghost.Down + " encuentro " + EncounterClose.Current + " mapa " + LocationManager.Current.Id + " jefe " + WorldState.Get("FinalBossBeaten") + " en mapa " + World.IsIn(fall, LocationManager.Current));
        if (host) AccessTools.Method(typeof(Dungeon5Destruction), "OnTriggerEnter2D").Invoke(fall, new object[] { null });
        yield return Until("derrumbe en los dos", 4, () => WorldState.Get("Dungeon5Destroyed") && !Player.Instance.Active);
        DG.Tweening.DOTween.timeScale = 4f;
        bool restored = false;
        Player.Restored += () => restored = true;
        yield return Until("los dos vuelven al pueblo", 40, () => restored);
        DG.Tweening.DOTween.timeScale = 1f;
        yield return new WaitForSecondsRealtime(3f);
    }

    // Contra los espiritus: larga uno, el otro va con el, y llega solo el que NO la largo
    private IEnumerator Spirits(bool host)
    {
        NpcTiny[] spirits = World.All<NpcTiny>(LocationManager.Current).Where(n => !WorldState.Get(n.name)).OrderBy(n => n.name).Take(2).ToArray();
        for (int i = 0; i < spirits.Length; i++)
        {
            NpcTiny spirit = spirits[i];
            bool starter = (i % 2 == 0) == host;
            Vector2 home = spirit.transform.position;
            var line = (Collider2D)AccessTools.Field(typeof(NpcTiny), "finishLine").GetValue(spirit);
            Func<bool> racing = () => (bool)AccessTools.PropertyGetter(typeof(NpcTiny), "isRacing").Invoke(spirit, null);
            CameraManager.StopStick();
            Player.Instance.SetPos(home + new Vector2(starter ? 5f : -12f, 5f), Vector2.up);
            yield return new WaitForSecondsRealtime(3f);
            if (starter) Player.Instance.SetPos(home, Vector2.up);
            yield return Until(spirit.name + " corren los dos", 9, racing);
            yield return new WaitForSecondsRealtime(1.5f);
            Check(spirit.name + " con los controles", Player.Instance.Active);
            if (!starter) { Player.Instance.SetPos(line.transform.position, Vector2.up); }
            yield return Until(spirit.name + " gana tambien el que no llego", 2, () => (bool)AccessTools.Field(typeof(NpcTiny), "playerHasWon").GetValue(spirit));
            DG.Tweening.DOTween.timeScale = 4f; // el espiritu tarda en llegar
            yield return Until(spirit.name + " queda libre en los dos", 60, () => WorldState.Get(spirit.name) && !spirit.gameObject.activeSelf);
            DG.Tweening.DOTween.timeScale = 1f;
            for (float end = Time.realtimeSinceStartup + 12f; Time.realtimeSinceStartup < end && !(Player.Instance.Active && !UIManager.TextMessage.IsOpen);)
            {
                if (UIManager.TextMessage.IsOpen) AccessTools.Method(typeof(TextMessage), "Close").Invoke(UIManager.TextMessage, null);
                yield return new WaitForSecondsRealtime(0.3f);
            }
            Check(spirit.name + " vuelven a jugar", Player.Instance.Active && Time.timeScale == 1f);
            yield return new WaitForSecondsRealtime(4f);
        }
    }

    private static void Touch(RaceCheckpoint mark) { AccessTools.Method(typeof(RaceCheckpoint), "OnTriggerEnter2D").Invoke(mark, new object[] { Player.Instance.ColliderHit }); }

    // Un jugador que solo habla el protocolo: repite el estado del host corrido unos metros
    private class Bot
    {
        public readonly TcpLink Link = new TcpLink("127.0.0.1");
        public byte Id;
        public int Names, Saves;
        public readonly HashSet<int> Senders = new HashSet<int>();
        private uint tick;
        private bool greeted;

        public void Send(Msg type, byte[] body) { Link.Send(new byte[] { 100, (byte)type }.Concat(body).ToArray(), true); }

        public void Update(byte[] state)
        {
            if (Link.Connected && !greeted)
            {
                greeted = true;
                var hello = new System.IO.MemoryStream();
                var w = new System.IO.BinaryWriter(hello);
                w.Write((byte)Msg.Hello); w.Write(MinishootCoop.Plugin.Version); w.Write(GameManager.BuildSettings.Version.ToString()); w.Write("Bot");
                Link.Send(hello.ToArray(), true);
            }
            byte[] data;
            while (Link.Receive(out data))
            {
                if (data[0] == (byte)Msg.Hello) continue;
                Senders.Add(data[0] - 100);
                if (data[1] == (byte)Msg.Roster) { Id = data[2]; Names = Math.Max(Names, (int)data[3]); }
                if (data[1] == (byte)Msg.Save) Saves++;
            }
            if (Saves == 0 || state == null) return;
            state = (byte[])state.Clone();
            state[state.Length - 1] = Id; // su propio color
            Buffer.BlockCopy(BitConverter.GetBytes(++tick), 0, state, 0, 4);
            Send(Msg.State, state);
        }
    }

    // Dos copias de verdad y dos jugadores de mentira; un quinto no entra
    private IEnumerator Four(bool host)
    {
        Bot[] bots = host ? new[] { new Bot(), new Bot() } : new Bot[0];
        Bot extra = null;
        Player.Instance.SetPos(new Vector2(53f, host ? 7f : 4f), Vector2.up);
        bool four = false, colors = false, late = false;
        float began = Time.realtimeSinceStartup;
        int coins = PlayerState.Currency[Currency.SuperCrystal];
        while (Time.realtimeSinceStartup < began + 24f)
        {
            float t = Time.realtimeSinceStartup - began;
            byte[] state = host ? StateBody() : null;
            foreach (Bot b in bots) if (t < 18f || b != bots[1]) b.Update(state);
            four |= Coop.Peers.Count == 3 && Coop.Peers.All(p => p.Here);
            if (four && Coop.Peers.Count == 3) colors |= Coop.Peers.Select(p => p.Color).Distinct().Count() == 3 && Resources.FindObjectsOfTypeAll<GameObject>().Count(g => g.name == "CoopPartner" && g.activeInHierarchy) == 3;
            if (host && t > 8f && extra == null) extra = new Bot();
            if (extra != null) extra.Update(null);
            if (host && t > 12f && !late)
            {
                late = true;
                bots[0].Send(Msg.World, Text("CoopFromBot"));
                bots[0].Send(Msg.Coins, new byte[8].Concat(BitConverter.GetBytes(5)).Concat(new byte[] { 0 }).ToArray());
            }
            if (host && t > 18f && bots[1].Link.Connected) bots[1].Link.Close();
            yield return null;
        }
        Check("se ven los cuatro", four, Coop.Peers.Count + " otros");
        Check("cuatro naves de distinto color", colors);
        Check("lo de un invitado llega a todos", WorldState.Get("CoopFromBot") && PlayerState.Currency[Currency.SuperCrystal] == coins + 5, "+" + (PlayerState.Currency[Currency.SuperCrystal] - coins));
        Check("si se va uno siguen los demas", Coop.Peers.Count == 2 && Coop.Instance.Playing && Coop.Peers.Any(p => p.Name != "Bot"), Coop.Peers.Count + " otros");
        if (!host) yield break;
        Check("numeros", bots[0].Id != bots[1].Id && bots[0].Id > 0 && bots[1].Id > 0 && bots[0].Names >= 2, bots[0].Id + " " + bots[1].Id + " ve " + bots[0].Names);
        Check("una partida cada uno", bots.All(b => b.Saves == 1));
        Check("un invitado recibe a los otros", bots[0].Senders.Contains(0) && bots[0].Senders.Contains(Other.Id) && !bots[0].Senders.Contains(bots[0].Id), string.Join(" ", bots[0].Senders.Select(x => x.ToString()).ToArray()));
        Check("el quinto no entra", extra.Id == 0 && extra.Saves == 0 && extra.Link.Closed != null, "" + extra.Link.Closed);
    }

    // Lo de la 0.6.0
    private IEnumerator Company(bool host)
    {
        AccessTools.Property(typeof(DebugTool), "GodModOn").SetValue(null, true, null);
        var auto = (BepInEx.Configuration.ConfigEntry<bool>)AccessTools.Field(typeof(Menu), "autoHealth").GetValue(null);
        var color = (BepInEx.Configuration.ConfigEntry<int>)AccessTools.Field(typeof(Menu), "look").GetValue(null);
        byte other = Other.Id;
        yield return Together("inicio");
        if (host) { auto.Value = true; Coop.Instance.SendHealth(); }
        CameraManager.StopStick();
        Player.Instance.SetPos(new Vector2(host ? 53f : 58f, 7f), Vector2.up);
        yield return new WaitForSecondsRealtime(2f);
        Check("dificultad sola", Coop.EnemyHealth == 2f && Menu.HealthFor(3) == 2.75f && Menu.HealthFor(4) == 3.5f, Coop.EnemyHealth.ToString());

        // color
        color.Value = host ? 4 : 5;
        yield return Until("color elegido", 3, () => Other.Look == (host ? 5 : 4) && Other.Ship.Visible);

        Color mine = Peer.Colors[color.Value];
        Check("mi nave del color", Player.Instance.Sprites.Any(s => s != null && Mathf.Abs(s.color.r - mine.r) + Mathf.Abs(s.color.g - mine.g) + Mathf.Abs(s.color.b - mine.b) < 0.05f));

        // senal, frase y emote, con las teclas de verdad
        AccessTools.Field(typeof(Talk), "nextAllowed").SetValue(null, 0f);
        Talk.Ping(new Vector2(host ? 50f : 61f, 9f));
        yield return Until("senal", 3, () => Talk.Marks.ContainsKey(other) && Talk.Marks[other].Pos == new Vector2(host ? 61f : 50f, 9f));
        yield return new WaitForSecondsRealtime(0.5f);
        yield return Press(Key.V);
        Check("abre las frases", Talk.Options == Talk.Phrases);
        yield return new WaitForSecondsRealtime(0.2f);
        Shot(role + "-lista");
        yield return Press(host ? Key.Digit1 : Key.Digit0);
        yield return Until("frase", 3, () => Talk.Speeches.ContainsKey(other) && Talk.Speeches[other].Text == Talk.Phrases[host ? 9 : 0]);
        yield return new WaitForSecondsRealtime(0.3f);
        Menu.Notify("Aviso de prueba: ¡ñandú!");
        yield return new WaitForSecondsRealtime(0.5f);
        Shot(role + "-frase");
        yield return new WaitForSecondsRealtime(1f);
        Transform inner = (Transform)AccessTools.Field(typeof(MinishootCoop.Avatar), "tweenable").GetValue(Other.Ship);
        if (host) { yield return Press(Key.V); yield return Press(Key.V); Check("abre los emotes", Talk.ShowingFaces); yield return Press(Key.Digit2); }
        else yield return Until("emote", 6, () => inner != null && Mathf.Abs(inner.localScale.x - 1f) > 0.02f);
        yield return new WaitForSecondsRealtime(2f);

        yield return Together("vida");
        // vida de los otros
        if (host) { PlayerState.SetStatsLevel(Stats.PowerSlowLevel, 1); Private.HpCurr.Invoke(Player.Instance.Destroyable, new object[] { (float)Player.Instance.Destroyable.HpMax - 1f }); }
        else yield return Until("vida del otro", 4, () => Other.HpMax > 0 && Other.Hp == Other.HpMax - 1);
        yield return new WaitForSecondsRealtime(1f);
        Shot(role + "-vida");

        // revivir de a varios: 3 s de uno y 4 s de otro
        var helper = new Peer(9, null) { Alive = true, RevivingWho = 77, Reviving = 4f };
        Coop.Peers.Add(helper);
        float sum = (float)AccessTools.Method(typeof(Ghost), "Progress").Invoke(null, new object[] { (byte)77, 3f });
        Coop.Peers.Remove(helper);
        Check("revivir entre varios suma", sum == 1f, sum.ToString());

        yield return Together("lenta");
        // camara lenta: la usa el host y la viven los dos
        if (host) { Player.Powers.LoadRatio[Power.Slow] = 1f; Player.Powers.UseSlow(); }
        yield return Until("camara lenta en los dos", 3, () => Player.Powers.InSlowMo && SGTime.SlowMotionScale < 0.9f);
        yield return new WaitForSecondsRealtime(1.8f);
        Check("misma velocidad", Mathf.Abs(SGTime.SlowMotionScale - 0.5f) < 0.05f, SGTime.SlowMotionScale.ToString());
        yield return Until("termina en los dos", 12, () => !Player.Powers.InSlowMo && SGTime.SlowMotionScale > 0.99f);

        yield return Together("lejos");
        // lejos: flecha y senal afuera de la pantalla
        if (!host) { CameraManager.StopStick(); Player.Instance.SetPos(new Vector2(110f, 30f), Vector2.up); }
        yield return new WaitForSecondsRealtime(3f);
        AccessTools.Field(typeof(Talk), "nextAllowed").SetValue(null, 0f);
        Talk.Ping((Vector2)Player.Position + new Vector2(0f, 40f));
        yield return new WaitForSecondsRealtime(1f);
        Shot(role + "-lejos");

        // mapa
        foreach (MapRegion m in Enum.GetValues(typeof(MapRegion))) if (PlayerState.Map.ContainsKey(m)) PlayerState.Map[m] = MapRegionState.Scanned;
        UIManager.OpenScreen(UIManager.Map, true);
        yield return new WaitForSecondsRealtime(1.5f);
        Shot(role + "-mapa");
        AccessTools.Method(typeof(UIManager), "TryClosingPauseScreen").Invoke(UIManager.Instance, null);
        yield return new WaitForSecondsRealtime(1.5f);

        yield return Together("resumen");
        // el menu jugando
        Coop.Instance.GetComponent<Menu>().Toggle();
        yield return new WaitForSecondsRealtime(0.5f);
        Shot(role + "-menu2");
        Check("la nave no se mueve con el menu", !PlayerInputs.Controls.Gameplay.enabled);
        Coop.Instance.GetComponent<Menu>().Toggle();
        yield return null;
        Check("se mueve al cerrarlo", PlayerInputs.Controls.Gameplay.enabled);
        // resumen
        Enemy victim = FirstEnemy();
        if (!host) { victim.Destroyable.Invincible = false; victim.Destroyable.GetDamaged(2f); }
        yield return new WaitForSecondsRealtime(4f);
        List<Score> all = Score.All();
        Check("resumen", all.Count == 2 && (host ? all[1] : all[0]).Damage > 0f && all[1].Name != "", string.Join(" / ", all.Select(x => x.Name + " " + x.Damage + " " + x.Kills + " " + x.Coins).ToArray()));
        Score.Toggle();
        yield return new WaitForSecondsRealtime(0.3f);
        Shot(role + "-resumen");
        Score.Toggle();

        yield return Together("corte");
        // corte: vuelve solo; una despedida, no
        if (host) { yield return new WaitForSecondsRealtime(2f); ((System.Net.Sockets.TcpClient)AccessTools.Field(typeof(TcpLink), "client").GetValue(Other.Link)).Close(); /* como si se cayera el cable */ yield return Until("se fue", 3, () => Coop.Peers.Count == 0); }
        else yield return Until("se corto", 8, () => Coop.Instance.Reconnecting);
        yield return Until("vuelve solo", 60, () => Coop.PartnerHere);
        yield return Until("deja de reintentar", 40, () => !Coop.Instance.Reconnecting && Coop.Instance.Playing && Player.Instance.Active);
        yield return new WaitForSecondsRealtime(3f);
        if (!host) Coop.Instance.Leave("me voy");
        yield return Until("despedida", 4, () => Coop.Peers.Count == 0);
        yield return new WaitForSecondsRealtime(4f);
        Check("no vuelve", !Coop.Instance.Reconnecting && (host || Coop.Peers.Count == 0));
        color.Value = -1;
        yield return Goodbye(host);
    }

    // Espera al otro en el mismo punto de la prueba
    private IEnumerator Together(string step)
    {
        WorldState.Set("CoopPaso" + role + step, true);
        yield return Until("juntos en " + step, 40, () => WorldState.Get("CoopPasohost" + step) && WorldState.Get("CoopPasoguest" + step));
    }

    private static readonly Dictionary<string, double> cost = new Dictionary<string, double>();
    private static readonly Dictionary<string, int> calls = new Dictionary<string, int>();
    private static void CostStart(out long __state) { __state = System.Diagnostics.Stopwatch.GetTimestamp(); }
    private static void CostEnd(System.Reflection.MethodBase __originalMethod, long __state)
    {
        string name = __originalMethod.DeclaringType.Name + "." + __originalMethod.Name;
        double had; int n;
        cost.TryGetValue(name, out had); calls.TryGetValue(name, out n);
        cost[name] = had + (System.Diagnostics.Stopwatch.GetTimestamp() - __state) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        calls[name] = n + 1;
    }

    // Cuanto tarda un cuadro con el mod y sacandole partes, en el mismo lugar
    private IEnumerator Smooth(bool host)
    {
        AccessTools.Property(typeof(DebugTool), "GodModOn").SetValue(null, true, null);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        CameraManager.StopStick();
        // donde hay mas enemigos juntos
        var all = World.All<EncounterOpen>(LocationManager.Current).SelectMany(e => e.GetComponentsInChildren<Enemy>(true)).Where(e => !(e is Boss) && !e.Destroyable.Invincible).Select(e => (Vector2)e.transform.position).ToList();
        Vector2 crowded = all.OrderByDescending(a => all.Count(b => (a - b).sqrMagnitude < 144f)).First();
        Player.Instance.SetPos(crowded + new Vector2(host ? -2f : 2f, 0f), Vector2.up);
        Menu.Hat = Menu.Trail = 2;
        ((BepInEx.Configuration.ConfigEntry<bool>)AccessTools.Field(typeof(Menu), "autoHealth").GetValue(null)).Value = false;
        ((BepInEx.Configuration.ConfigEntry<float>)AccessTools.Field(typeof(Menu), "enemyHealth").GetValue(null)).Value = 10f;
        if (host) Coop.Instance.SendHealth();
        yield return Together("fps");
        yield return new WaitForSecondsRealtime(3f);
        // lo que cuesta guardar, con una partida avanzada: 12 cosas en 12 cuadros, como en una pelea
        for (int i = 0; i < 1500; i++) WorldState.State["CoopFps" + i] = true;
        yield return Sample("antes de guardar");
        cost.Clear(); calls.Clear();
        var saving = new Harmony("coop.guardar");
        foreach (string m in new[] { "SaveSlot", "StoreSaveFile" }) saving.Patch(AccessTools.Method(typeof(SaveManager), m), new HarmonyMethod(typeof(Smoke), "CostStart"), new HarmonyMethod(typeof(Smoke), "CostEnd"));
        yield return new WaitForSecondsRealtime(0.5f);
        cost.Clear(); calls.Clear();
        var beats = new List<float>();
        double inside = 0;
        for (int i = 0; i < 60; i++) { long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); PlayerState.SetCurrency(Currency.SuperCrystal, i % 2 == 0 ? 1 : -1); inside += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; yield return null; beats.Add(Time.unscaledDeltaTime * 1000f); }
        saving.UnpatchSelf();
        // el juego original: juntar y escribir
        SaveManager.SaveSlot(true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string each = "";
        for (int i = 0; i < 6; i++)
        {
            clock.Reset(); clock.Start(); SaveManager.SaveSlot(true); double gather = clock.Elapsed.TotalMilliseconds;
            SaveManager.StoreSaveFile(true); each += gather.ToString("0.0") + "+" + (clock.Elapsed.TotalMilliseconds - gather).ToString("0.0") + " ";
            yield return new WaitForSecondsRealtime(0.2f);
        }
        clock.Reset(); clock.Start(); ES3.CreateBackup(SaveManager.CurrentFile);
        Logger.LogMessage("FPS juntar+escribir en ms: " + each + " respaldo " + clock.Elapsed.TotalMilliseconds.ToString("0.0"));
        // lo anotado llega al archivo cuando el juego lo pide
        PlayerState.SetCurrency(Currency.SuperCrystal, 7);
        SaveManager.StoreSaveFile(true);
        Check("guarda lo ultimo", ES3.Load("CollectableFound", SaveManager.CurrentFile, PlayerState.CurrencyDefault)[Currency.SuperCrystal] == PlayerState.Currency[Currency.SuperCrystal] && ES3.Load("WorldState", SaveManager.CurrentFile, WorldState.Default).ContainsKey("CoopFps1499"));
        Logger.LogMessage("FPS guardando: moneda " + (inside / 60).ToString("0.00") + " ms, medio " + beats.Average().ToString("0.0") + " ms, peor " + beats.Max().ToString("0.0") + "; " + string.Join("; ", cost.Select(p => p.Key + " " + (p.Value / calls[p.Key]).ToString("0.00") + " ms cada una x" + calls[p.Key]).ToArray()));
        for (int i = 0; i < 1500; i++) WorldState.State.Remove("CoopFps" + i);
        if (Environment.GetEnvironmentVariable("COOP_PLACE") == "guardar") yield break;
        var harmony = new Harmony("coop.costo");
        for (int round = 0; round < 2; round++)
        {
            yield return Sample("todo " + round);
            Hud.Instance.enabled = false; Hud.Instance.Canvas.enabled = false;
            yield return Sample("sin carteles " + round);
            Hud.Instance.enabled = true; Hud.Instance.Canvas.enabled = true;
            Coop.Instance.enabled = false;
            GameObject[] copies = Resources.FindObjectsOfTypeAll<GameObject>().Where(g => (g.name == "CoopPartner" || g.name == "CoopOutfit") && g.activeSelf).ToArray();
            foreach (GameObject g in copies) g.SetActive(false);
            yield return Sample("sin coop ni naves " + round);
            foreach (GameObject g in copies) if (g != null) g.SetActive(true);
            Coop.Instance.enabled = true;
            yield return new WaitForSecondsRealtime(1f);
        }
        var parts = new[] { AccessTools.Method(typeof(Coop), "Update"), AccessTools.Method(typeof(Coop), "LateUpdate"), AccessTools.Method(typeof(Hud), "LateUpdate"), AccessTools.Method(typeof(Menu), "Update"),
            AccessTools.Method(typeof(Coop), "SendState"), AccessTools.Method(typeof(World), "ApplyPuppets"), AccessTools.Method(typeof(World), "SendEnemies"), AccessTools.Method(typeof(World), "OnEnemies"),
            AccessTools.Method(typeof(Progress), "CountFound"), AccessTools.Method(typeof(Profile), "Tick"), AccessTools.Method(typeof(MinishootCoop.Avatar), "Update"), AccessTools.Method(typeof(MinishootCoop.Avatar), "Build"),
            AccessTools.Method(typeof(AIPatternManager), "MiniUpdate"), AccessTools.Method(typeof(AIFollow), "MiniUpdate"), AccessTools.Method(typeof(SaveManager), "SaveSlot"), AccessTools.Method(typeof(SaveManager), "StoreSaveFile") };
        foreach (System.Reflection.MethodInfo m in parts)
            harmony.Patch(m, new HarmonyMethod(typeof(Smoke), "CostStart"), new HarmonyMethod(typeof(Smoke), "CostEnd"));
        cost.Clear(); calls.Clear();
        yield return Sample("partes");
        Logger.LogMessage("FPS partes: " + string.Join("; ", cost.OrderByDescending(p => p.Value).Select(p => p.Key + " " + (p.Value / sampled).ToString("0.000") + " ms/cuadro x" + calls[p.Key]).ToArray()));
        harmony.UnpatchSelf();
        // y sin ninguno de los agregados del mod al codigo del juego
        Coop.Instance.enabled = false;
        new Harmony("gotto.minishoot.coop").UnpatchSelf();
        yield return Sample("sin parches");
        Menu.Hat = Menu.Trail = 0;
    }

    private static int sampled;
    private IEnumerator Sample(string name)
    {
        yield return new WaitForSecondsRealtime(0.5f);
        var times = new List<float>();
        int gcs = GC.CollectionCount(0);
        for (float t = 0f; t < 4f; t += Time.unscaledDeltaTime) { Player.Weapon.Use(Time.realtimeSinceStartup * 120f % 360f); yield return null; times.Add(Time.unscaledDeltaTime * 1000f); }
        sampled = times.Count;
        times.Sort();
        Logger.LogMessage("FPS " + name + ": medio " + times.Average().ToString("0.00") + " ms, mediana " + times[times.Count / 2].ToString("0.00") + ", 1% peor " + times[times.Count * 99 / 100].ToString("0.0")
            + ", enemigos " + FindObjectsOfType<Enemy>().Count(e => e.Active && !e.Destroyable.IsDestroyed) + ", balas " + FindObjectsOfType<Bullet>().Length + ", peor " + times.Last().ToString("0.0") + ", cuadros " + sampled + ", gc " + (GC.CollectionCount(0) - gcs));
    }

    // Lo de la 0.6.1: estela, sombrero, mirar a otro y el aviso de versiones
    private IEnumerator Dressed(bool host)
    {
        Check("version vieja", Coop.VersionProblem("Ana", "0.6.0", GameManager.BuildSettings.Version.ToString()).EndsWith("Tiene que actualizar Ana"), Coop.VersionProblem("Ana", "0.6.0", ""));
        Check("version nueva", Coop.VersionProblem("Ana", "9.10.0", "").EndsWith("Tenés que actualizar vos"));
        Check("misma version", Coop.VersionProblem("Ana", MinishootCoop.Plugin.Version, GameManager.BuildSettings.Version.ToString()) == null);
        Check("distancia de los dibujos", Hats.Distance(new[] { new Vector2(0, 0), new Vector2(0, 10), new Vector2(10, 10), new Vector2(10, 0) }, new Vector2(5, 4)) == -4f);
        AccessTools.Property(typeof(DebugTool), "GodModOn").SetValue(null, true, null);
        CameraManager.StopStick();
        Player.Instance.SetPos(new Vector2(host ? 53f : 58f, 7f), Vector2.up);
        for (int i = 1; i <= Hats.Names.Length; i++)
        {
            Menu.Hat = i;
            Menu.Trail = host ? i : 9 - i;
            int color = host ? 9 - i : i;
            yield return Together("sombrero" + i);
            yield return Until("se ve el sombrero " + i, 3, () => Other.Hat == i && Other.Trail == color);
            Vector2 way = new[] { Vector2.up, Vector2.right, Vector2.down, Vector2.left, new Vector2(1f, 1f), new Vector2(-1f, -1f) }[i - 1].normalized;
            for (float t = 0f; t < 0.7f; t += Time.unscaledDeltaTime) { Player.Instance.SetPos(new Vector2(host ? 53f : 58f, 4f) + way * (4f * t - 1.4f), way); yield return null; }
            Shot(role + "-galas" + i);
            SpriteRenderer worn = GameObject.Find("CoopOutfit").GetComponentInChildren<SpriteRenderer>();
            Check("sombrero atras " + i, FindObjectsOfType<SpriteRenderer>().Where(s => s.name == "Hat" && s.sprite == worn.sprite)
                .Any(s => Vector2.Dot(s.transform.up, way) < -0.9f && Vector2.Distance(s.transform.position, Player.Instance.transform.position) < 1.5f && Vector2.Dot(s.transform.position - Player.Instance.transform.position, way) < 0f));
        }
        Coop.Instance.GetComponent<Menu>().Toggle();
        yield return new WaitForSecondsRealtime(0.5f);
        string me = host ? "Capitán" : "Grumete", pal = host ? "Grumete" : "Capitán";
        int pings = Talk.Marks.Count;
        yield return Together("nombres");
        yield return PressAt(Where(Coop.MyName == "" ? "Compañero" : Coop.MyName));
        var typed = Coop.Instance.GetComponent<Menu>();
        Check("escribe el nombre jugando", typed.TypingName);
        ((BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(typeof(Menu), "nickname").GetValue(null)).Value = me;
        yield return Press(Key.G);
        yield return Press(Key.Enter);
        Check("termina el nombre", !typed.TypingName && typed.IsOpen);
        yield return Until("cambia el nombre del otro", 3, () => Other.Name.StartsWith(pal));
        Check("escribir no marca lugares", Talk.Marks.Count == pings);
        Shot(role + "-menu3");
        Coop.Instance.GetComponent<Menu>().Toggle();

        // el juego vuelve la nave a blanco con cada golpe y al reaparecer
        var look = (BepInEx.Configuration.ConfigEntry<int>)AccessTools.Field(typeof(Menu), "look").GetValue(null);
        SpriteRenderer hull = Player.Instance.Sprite;
        Check("nave blanca sin elegir", Player.Instance.Destroyable.SpritesToFlash.All(s => s.color == Color.white), string.Join(" ", Player.Instance.Sprites.Select(s => s.name + s.color).ToArray()));
        look.Value = host ? 4 : 5;
        Color chosen = Peer.Colors[look.Value];
        yield return new WaitForSecondsRealtime(0.3f);
        Check("color elegido", hull.color == chosen, hull.color.ToString());
        Fx.RestoreShipVisual(Player.Instance);
        yield return null; yield return null;
        Check("color al reaparecer", hull.color == chosen, hull.color.ToString());
        Fx.FlashShip(Player.Instance.Destroyable, 1f, true);
        float dark = 1f;
        for (float t = 0f; t < 0.9f; t += Time.unscaledDeltaTime) { dark = Mathf.Min(dark, hull.color.maxColorComponent); yield return null; }
        Check("titila sin apagarse", dark > 0.4f && dark < 0.8f, dark.ToString("0.00"));
        yield return new WaitForSecondsRealtime(0.8f);
        Check("color despues del golpe", hull.color == chosen, hull.color.ToString());

        yield return Together("lejos");
        if (!host) { Player.Instance.SetPos(new Vector2(110f, 30f), Vector2.up); }
        yield return new WaitForSecondsRealtime(3f);
        if (!host)
        {
            AccessTools.Property(typeof(DebugTool), "GodModOn").SetValue(null, false, null);
            GameSettings.SetInvincibility(false);
            Player.Instance.Destroyable.GetDamaged(999f, "", default(Vector2), true, true);
            yield return Until("caido", 5, () => Ghost.Down);
            yield return new WaitForSecondsRealtime(2.5f); // que termine el parpadeo del golpe
            Check("color caido", hull.color.a < 1f && Mathf.Abs(hull.color.r - chosen.r) + Mathf.Abs(hull.color.g - chosen.g) + Mathf.Abs(hull.color.b - chosen.b) < 0.02f, hull.color.ToString());
            yield return Press(Key.Tab);
            Check("mira al otro", Ghost.Watched == Other);
            yield return new WaitForSecondsRealtime(3f);
            Check("la camara llega", Vector2.Distance(CameraManager.Instance.transform.position, Other.Pos) < 5f, CameraManager.Instance.transform.position + " " + Other.Pos);
            Shot(role + "-mirando");
            yield return Press(Key.Tab);
            Check("despues, a mi nave", Ghost.Watched == null && CameraManager.Instance.Target == Player.Instance.transform);
            yield return Press(Key.Tab);
            Check("otra vez al otro", Ghost.Watched == Other);
            Ghost.Revive();
            yield return null; yield return null;
            Check("color al revivir", hull.color == chosen, hull.color.ToString());
            Check("al revivir vuelve", Ghost.Watched == null && CameraManager.Instance.Target == Player.Instance.transform);
        }
        else yield return new WaitForSecondsRealtime(4f);
        yield return Together("fin");
        look.Value = -1;
        yield return null; yield return null;
        Check("vuelve al del juego", hull.color == Color.white, hull.color.ToString());
        Menu.Hat = Menu.Trail = 0;
        yield return Until("se saca el sombrero", 3, () => Other.Hat == 0 && GameObject.Find("CoopOutfit") == null);
        yield return new WaitForSecondsRealtime(2f);
    }

    // El host cierra: el invitado no se queda reintentando
    private IEnumerator Goodbye(bool host)
    {
        if (!host) yield return Rejoin();
        yield return Until("entra de nuevo", 60, () => Coop.PartnerHere);
        yield return new WaitForSecondsRealtime(2f);
        if (host) Coop.Instance.Leave("cierro");
        yield return Until("cierra el host", 5, () => !Coop.Instance.HasSession && !Coop.Instance.Reconnecting);
        yield return new WaitForSecondsRealtime(0.5f);
        Check("el invitado sabe por que", host || Coop.Instance.Status.Contains("cerr"), Coop.Instance.Status);
    }

    private static IEnumerator PressAt(Vector2 at)
    {
        InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at });
        yield return null; yield return null;
        InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at }.WithButton(MouseButton.Left));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at });
        yield return null; yield return null;
    }

    private static IEnumerator Press(Key key)
    {
        InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(key));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
        yield return null; yield return null;
    }

    private static byte[] Text(string s) { var m = new System.IO.MemoryStream(); new System.IO.BinaryWriter(m).Write(s); return m.ToArray(); }

    private static byte[] StateBody()
    {
        var m = new System.IO.MemoryStream();
        var w = new System.IO.BinaryWriter(m);
        w.Write(0u); w.Write(LocationManager.Current.Id); w.Write(Time.unscaledTime);
        AccessTools.Method(typeof(MinishootCoop.Avatar), "Write").Invoke(null, new object[] { w });
        w.Write(true); w.Write(false); w.Write(0f); w.Write(0f); w.Write((byte)0); w.Write(0f); w.Write((byte)2); w.Write((byte)5);
        w.Write((byte)1); w.Write((byte)2); w.Write((byte)5); // estela, sombrero y color
        return m.ToArray();
    }

    private static IEnumerator SameInstant() // las dos copias comparten el reloj de esta PC
    {
        const long Slot = 40000000L; // 4 s
        long at = (DateTime.UtcNow.Ticks / Slot + 1) * Slot;
        if (at - DateTime.UtcNow.Ticks < Slot / 4) at += Slot;
        while (at - DateTime.UtcNow.Ticks > Slot / 10) yield return null;
        while (DateTime.UtcNow.Ticks < at) { } // congelada: no puede enterarse antes de lo que hace la otra
    }

    // El invitado arma su arbol, se va y vuelve
    private IEnumerator Tree(bool host)
    {
        if (host)
        {
            PlayerState.StatsLevel[Stats.FireRate] = 3; PlayerState.StatsLevel[Stats.MoveSpeed] = 1; PlayerState.StatsPoints = 2; PlayerState.XpTotal = 850;
            PlayerState.SetStatsLevel(Stats.PowerBombLevel, 3); // el primer nivel es de los dos
            Coop.Instance.Leave("prueba");
            ES3.DeleteKey("CoopGuest_" + Profile.LocalId, Private.SaveCache); // ya entro al empezar la prueba
            Coop.Instance.HostLan(); // el invitado entra por primera vez a una partida ya avanzada
        }
        else { yield return Until("se corto", 20, () => !Coop.Instance.HasSession); yield return Rejoin(); }
        yield return Until("de vuelta", 90, () => Coop.PartnerHere);
        if (!host)
        {
            Logger.LogMessage("arbol al entrar: " + Describe());
            Check("primera vez: puntos devueltos", PlayerState.StatsLevel[Stats.FireRate] == 0 && PlayerState.StatsLevel[Stats.PowerBombLevel] == 1 && PlayerState.StatsPoints > 2 && PlayerState.XpTotal == 850);
            PlayerState.SetStatsPoint(-2); PlayerState.SetStatsLevel(Stats.BulletSpeed, 2); PlayerState.SetStatsLevel(Stats.PowerBombLevel, 1); PlayerState.SetXpTotal(123);
            string mine = Describe();
            yield return new WaitForSecondsRealtime(2f);
            Coop.Instance.Leave("me voy");
            yield return new WaitForSecondsRealtime(3f);
            yield return Rejoin();
            yield return Until("de vuelta otra vez", 90, () => Coop.PartnerHere);
            Check("conserva su arbol", Describe() == mine, mine + " -> " + Describe());
        }
        else
        {
            string mine = Describe();
            yield return Until("el invitado se fue", 60, () => Coop.Peers.Count == 0);
            yield return Until("de vuelta otra vez", 90, () => Coop.PartnerHere);
            yield return new WaitForSecondsRealtime(5f);
            Check("el arbol del host no cambia", Describe().Substring(6) == mine.Substring(6), mine + " -> " + Describe());
        }
        yield return new WaitForSecondsRealtime(4f);
    }

    private static string Describe()
    {
        return "xp " + PlayerState.XpTotal + " puntos " + PlayerState.StatsPoints + " cristales " + PlayerState.Currency[Currency.SuperCrystal] + " " + string.Join(" ", PlayerHelper.StatsUIOrder.Select(s => s + "=" + PlayerState.StatsLevel[s]).ToArray());
    }

    private IEnumerator Rejoin()
    {
        for (float retry = 0f, end = Time.realtimeSinceStartup + 100f; !Coop.Instance.Playing && Time.realtimeSinceStartup < end;)
        {
            if (!Coop.Instance.HasSession && Time.realtimeSinceStartup > retry) { retry = Time.realtimeSinceStartup + 3f; Coop.Instance.JoinLan("127.0.0.1"); }
            yield return null;
        }
    }

    private static bool HasBigBoss(EncounterClose e) { var b = e.GetComponentInChildren<Boss>(true); return b != null && !b.MiniBoss; }

    private IEnumerator Item(bool host, string name, Pickup item, bool both, Func<int> count)
    {
        CameraManager.StopStick();
        Vector2 at = item.transform.position;
        Player.Instance.SetPos(at + new Vector2(host ? 4f : -4f, 0f), Vector2.up);
        int before = count(); // antes de esperar: el otro puede llegar primero
        yield return new WaitForSecondsRealtime(3f);
        if (host || both) Player.Instance.SetPos(at, Vector2.up);
        bool saw = false;
        for (float end = Time.realtimeSinceStartup + 9f; Time.realtimeSinceStartup < end;)
        {
            if (!saw && !Player.Instance.Active && item.transform.localScale.x > 1.1f) { saw = true; Shot(role + "-" + name.Replace(' ', '-')); }
            yield return null;
        }
        Check(name + ": ve la escena", saw);
        Check(name + ": uno solo", count() == before + 1, before + " -> " + count());
        Check(name + ": termina", Player.Instance.Active && item.Owned && !item.gameObject.activeSelf && CameraManager.Instance.Target == Player.Instance.transform);
    }

    private static Enemy FirstEnemy()
    {
        return World.All<EncounterOpen>(LocationManager.Current)
            .SelectMany(e => e.GetComponentsInChildren<Enemy>(true))
            .Where(e => !e.Destroyable.IsDestroyed && e.PatternManager != null && !e.AISneak && e.Size == 2 && !e.Destroyable.Invincible && !e.name.Contains("Solid"))
            .OrderBy(e => e.name + e.AIRestorable.PositionOrigin).FirstOrDefault();
    }

    private IEnumerator Run()
    {
        bool host = role == "host";
        while (GameManager.State != GameState.Title && !(UIManager.StarterScreen != null && UIManager.StarterScreen.IsOpen)) yield return null;
        yield return new WaitForSecondsRealtime(2f);
        AudioListener.volume = 0f;
        if (role == "menu")
        {
            // 30 clics en "Crear partida LAN"; los que pisa el mouse real de la PC no cuentan
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            UIManager.OpenTitle();
            InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(Key.F8));
            yield return null; yield return null;
            InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
            yield return new WaitForSecondsRealtime(0.5f);
            int hits = 0, disturbed = 0;
            for (int i = 0; i < 30; i++)
            {
                var at = new Vector2(100f, Screen.height - 104f);
                InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at }.WithButton(MouseButton.Left));
                yield return null;
                bool moved = Vector2.Distance(Mouse.current.position.ReadValue(), at) > 1f || !Mouse.current.leftButton.isPressed;
                yield return null; yield return null;
                if (Coop.Instance.HasSession) hits++;
                else if (moved) disturbed++;
                Coop.Instance.Leave("otra vez");
                InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at });
                yield return null; yield return null;
            }
            Check("clics del menu", hits + disturbed == 30 && hits > 0, hits + " bien, " + disturbed + " pisados por el mouse real");
            Logger.LogMessage("FIN fallos=" + failures);
            Application.Quit();
            yield break;
        }
        if (role == "steam")
        {
            Check("steam iniciado", SteamManager.Initialized);
            Coop.Instance.HostSteam();
            yield return Until("sala creada", 20, () => Coop.Instance.CanInvite);
            Logger.LogMessage("estado: " + Coop.Instance.Status);
            Coop.Instance.Leave("fin");
            Logger.LogMessage("FIN fallos=" + failures);
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
            yield break;
        }
        // sin ventana (-Hidden) no hay teclado ni mouse
        if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
        TcpLink.Port = 47790; // la partida real de esta PC usa el 47777
        UserSettingsData.StarterScreenSeen = true;
        yield return Until("controles", 60, () => PlayerInputs.Controls != null);
        var menu = Coop.Instance.GetComponent<Menu>();
        var nickname = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(typeof(Menu), "nickname").GetValue(null);
        nickname.ConfigFile.SaveOnConfigSet = false; // las dos copias comparten el archivo
        nickname.Value = "";
        Menu.Hat = Menu.Trail = 0;
        ((BepInEx.Configuration.ConfigEntry<int>)AccessTools.Field(typeof(Menu), "look").GetValue(null)).Value = -1; // lo que dejo elegido otra prueba
        menu.Toggle();
        menu.TypingName = true;
        Check("no juega mientras escribe", !PlayerInputs.Controls.Gameplay.enabled);
        foreach (char c in (host ? "Anfitrión <b>" : "Ñandúx\b")) AccessTools.Method(typeof(Menu), "Type").Invoke(menu, new object[] { c });
        yield return new WaitForSecondsRealtime(1f);
        Shot(role + "-menu");
        menu.Toggle();
        yield return null; yield return null;
        Shot(role + "-titulo");
        Check("vuelve a jugar al terminar", PlayerInputs.Controls.Gameplay.enabled);
        if (host)
        {
            SaveManager.CurrentSlot = 98;
            SaveManager.DeleteFileAndBackup(SaveManager.GetFileName(98));
            GameManager.Instance.skipIntro = true;
            GameManager.Instance.CheckSaveFile(0);
            yield return Until("host en juego", 120, () => GameManager.InGame && Player.Instance.Active);
            WorldState.Set("CoopBeforeJoin", true);
            // el menu con teclado y mouse reales: F8 y clics hacia abajo hasta dar con "Crear partida LAN"
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(Key.F8));
            yield return null; yield return null;
            InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
            yield return new WaitForSecondsRealtime(0.5f);
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), "menu.png"));
            yield return new WaitForSecondsRealtime(0.5f);
            var mouse = new MouseState { position = Where("CREAR EN LAN") };
            InputSystem.QueueStateEvent(Mouse.current, mouse.WithButton(MouseButton.Left));
            yield return null; yield return null;
            InputSystem.QueueStateEvent(Mouse.current, mouse.WithButton(MouseButton.Left, false));
            yield return null; yield return null;
            Check("menu crea la partida", Coop.Instance.HasSession);
            if (menu.IsOpen) menu.Toggle();
            if (!Coop.Instance.HasSession) Coop.Instance.HostLan();
        }
        else
        {
            UIManager.OpenTitle();
            float retry = 0f;
            while (!Coop.Instance.HasSession || !Coop.Instance.Playing)
            {
                if (!Coop.Instance.HasSession && Time.realtimeSinceStartup > retry)
                {
                    retry = Time.realtimeSinceStartup + 3f;
                    Coop.Instance.JoinLan("127.0.0.1");
                }
                if (Time.realtimeSinceStartup > 240f) break;
                yield return null;
            }
        }
        yield return Until("sincronizado", 180, () => Coop.Instance.Playing);
        yield return Until("ve al companero", 60, () => Coop.PartnerHere);
        yield return new WaitForSecondsRealtime(3f);
        if (!host)
        {
            Check("save del host", WorldState.Get("CoopBeforeJoin"));
            Check("aparece al lado", Vector2.Distance((Vector2)Player.Position, Other.Pos) < 6f, Player.Position + " " + Other.Pos);
        }
        Check("nombre elegido", Other.Name == (host ? "Ñandú" : "Anfitrión <b>"), Other.Name);
        Check("numero propio", (Coop.Me == 0) == host, Coop.Me.ToString()); // el invitado nunca es el 0
        yield return Until("avatar", 10, () => GameObject.Find("CoopPartner") != null); // se arma al recuperar el control

        // progreso compartido, en los dos sentidos
        if (host) { PlayerState.SetSkill(Skill.Dash, true); PlayerState.SetModule(Modules.Compass, true); WorldState.Set("CoopFromHost", true); }
        else { PlayerState.SetSkill(Skill.Supershot, true); WorldState.Set("CoopFromGuest", true); }
        yield return new WaitForSecondsRealtime(1f);
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), role + "-aviso.png"));
        yield return Until("progreso", 10, () => PlayerState.Skills[Skill.Dash] && PlayerState.Skills[Skill.Supershot]
            && PlayerState.Modules[Modules.Compass] && WorldState.Get("CoopFromHost") && WorldState.Get("CoopFromGuest"));

        // enemigos: ambos junto al mismo, el invitado un poco despues
        GameSettings.SetInvincibility(true);
        if (host)
        {
            CameraManager.StopStick();
            LocationManager.SetLocation("Overworld");
            Player.Instance.SetPos(LocationManager.Current.Checkpoints.First(c => c.name == GameManager.OverworldCheckpoint0).transform.position, Vector2.up);
        }
        else
        {
            yield return new WaitForSecondsRealtime(2f);
            Coop.Instance.TeleportToPartner();
        }
        yield return Until("mismo mapa", 15, () => LocationManager.Current.Id == "Overworld" && Coop.PartnerHere);
        yield return new WaitForSecondsRealtime(1f);
        Check("F9 junto al companero", Vector2.Distance((Vector2)Player.Position, Other.Pos) < 1f && Vector2.Distance(CameraManager.Camera.transform.position, Player.Position) < 8f, Player.Position + " " + CameraManager.Camera.transform.position);
        yield return new WaitForSecondsRealtime(3f);
        // orientacion de la nave copiada
        if (!WorldState.Get("CaveBulletNumber0")) { WorldState.State["CaveBulletNumber0"] = true; PlayerState.SetStatsLevel(Stats.BulletNumber, 1); } // el nivel sale de los items

        Player.Instance.UpdateStats();
        Player.Instance.SetPos(new Vector2(53f, host ? 7f : 4f), Vector2.up);
        yield return new WaitForSecondsRealtime(2f);
        // copiar la nave en pleno gesto (giro de 180) no la deja torcida
        Player.Instance.Tweenable.localEulerAngles = new Vector3(0f, 0f, 180f);
        Other.Ship.Drop();
        yield return null; yield return null;
        Player.Instance.Tweenable.localEulerAngles = Vector3.zero;
        Transform shipBody = GameObject.Find("CoopPartner").GetComponentsInChildren<SpriteRenderer>(true).First(s => s.name == "Sprite").transform;
        float crooked = Mathf.Abs(Mathf.DeltaAngle(shipBody.localEulerAngles.z, Player.Instance.Sprite.transform.localEulerAngles.z));
        Check("nave derecha", crooked < 1f, crooked.ToString("0") + " grados");
        if (host) SetHealth(1f); // el resto de la prueba cuenta vida exacta
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COOP_ONLY")) && Environment.GetEnvironmentVariable("COOP_ONLY") != "boton" && Environment.GetEnvironmentVariable("COOP_ONLY") != "disparos")
        {
            yield return News(host);
            Logger.LogMessage("FIN fallos=" + failures);
            yield return new WaitForSecondsRealtime(2f);
            Application.Quit();
            yield break;
        }
        // boton del piso: lo aprieta el host, el invitado lo ve bajar y ve la cinematica
        Unlocker button = World.All<Unlocker>(LocationManager.Current)
            .Where(u => u.Target is DoorLocked && !u.Target.Unlocked && (KeyUse)Private.ButtonKey.GetValue(u) == KeyUse.None
                && ((Unlocker[])AccessTools.Field(typeof(Unlocker), "group").GetValue(u)).Length == 0
                && (bool)AccessTools.Field(typeof(Unlocker), "travelingToTarget").GetValue(u))
            .OrderBy(u => u.name + (Vector2)u.transform.position).First();
        Vector2 spotB = button.transform.position;
        Vector2 door = button.Target.transform.position;
        Logger.LogMessage("boton " + button.name + " " + spotB + " puerta " + button.Target.name + " " + door);
        Player.Instance.SetPos(spotB + new Vector2(host ? 5f : -5f, 0f), Vector2.up);
        yield return new WaitForSecondsRealtime(3f);
        if (host) Player.Instance.SetPos(spotB, Vector2.up);
        float closest = 999f; bool frozen = false; bool shot = false;
        for (float end = Time.realtimeSinceStartup + 10f; Time.realtimeSinceStartup < end;)
        {
            closest = Mathf.Min(closest, Vector2.Distance(CameraManager.Instance.transform.position, door));
            frozen |= !Player.Instance.Active;
            if (!shot && closest < 0.5f && button.Target.Unlocked) { shot = true; yield return new WaitForSecondsRealtime(0.3f); ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), role + "-puerta.png")); }
            yield return null;
        }
        Check("boton apretado", Switches.IsPressed(button));
        Check("ve la cinematica", closest < 1f && frozen, closest.ToString("0.0"));
        Check("puerta abierta", button.Target.Unlocked && ((DoorLocked)button.Target).SpriteAbove.size == ((DoorLocked)button.Target).GetDoorPartSize(true, true));
        Check("vuelve a jugar", Player.Instance.Active && Time.timeScale == 1f && CameraManager.Instance.enabled);
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), role + "-nave.png"));
        yield return new WaitForSecondsRealtime(0.5f);
        Check("nave sin rayos", GameObject.Find("CoopPartner").GetComponentsInChildren<SpriteRenderer>(true).Where(s => s.enabled).All(s => s.bounds.size.y < 1.5f));
        // marcador: el invitado se aleja
        if (!host) { CameraManager.StopStick(); Player.Instance.SetPos(spotB + new Vector2(-60f, 25f), Vector2.up); }
        yield return new WaitForSecondsRealtime(1.5f);
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), role + "-lejos.png"));
        yield return new WaitForSecondsRealtime(0.5f);
        if (Environment.GetEnvironmentVariable("COOP_ONLY") == "boton") { Logger.LogMessage("FIN fallos=" + failures); yield return new WaitForSecondsRealtime(2f); Application.Quit(); yield break; }

        Enemy enemy = FirstEnemy();
        Check("hay enemigo", enemy != null);
        if (enemy == null)
        {
            Logger.LogMessage("FIN fallos=" + failures);
            Application.Quit();
            yield break;
        }
        Vector2 origin = enemy.AIRestorable.PositionOrigin;
        Logger.LogMessage("enemigo " + enemy.name + " " + origin);
        if (!host) yield return new WaitForSecondsRealtime(1.5f);
        Player.Instance.SetPos(origin + new Vector2(host ? -6f : 6f, -5f), Vector2.up);
        yield return Until("enemigo activo", 10, () => enemy.Active);
        yield return new WaitForSecondsRealtime(3f);
        var net = World.Find(enemy);
        if (!host) Check("es marioneta", net.Puppet);
        else Check("es dueno", !net.Puppet);
        Check("enemigo vivo", !enemy.Destroyable.IsDestroyed, enemy.Destroyable.HpCurr + "/" + enemy.Destroyable.HpMax);
        int steps = net.Step;
        float worst = 0f;
        for (float end = Time.realtimeSinceStartup + 5f; Time.realtimeSinceStartup < end;)
        {
            if (!host) worst = Mathf.Max(worst, Lag(enemy, net));
            yield return null;
        }
        if (!host) Check("sigue al dueno", worst < 2.5f, worst.ToString("0.00"));
        Check("avanza el patron", net.Step != steps, steps + " -> " + net.Step);

        // disparos
        int seen = 0;
        float lastShot = 0f;
        if (!WorldState.Get("CaveBulletNumber0")) { WorldState.State["CaveBulletNumber0"] = true; PlayerState.SetStatsLevel(Stats.BulletNumber, 1); } // el nivel sale de los items
        Player.Instance.UpdateStats();
        for (float end = Time.realtimeSinceStartup + 4f; Time.realtimeSinceStartup < end;)
        {
            // una partida nueva casi no tiene cadencia de tiro: se fuerza cada 0,2 s
            if (host && Time.time - lastShot > 0.2f) { lastShot = Time.time; AccessTools.Field(typeof(PlayerWeapon), "firerateCnt").SetValue(Player.Weapon, 99f); }
            if (host) Player.Weapon.Use(Time.realtimeSinceStartup * 120f % 360f);
            seen = Mathf.Max(seen, PlayerData.BulletTypes.Sum(p => EmissionPools.Get(p).Active.Count));
            yield return null;
        }
        Check("ve los disparos", launched > 5, launched + " lanzados, " + seen + " a la vez");
        if (Environment.GetEnvironmentVariable("COOP_ONLY") == "disparos") { Logger.LogMessage("FIN corto"); yield return new WaitForSecondsRealtime(4f); Application.Quit(); yield break; }
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Environment.GetEnvironmentVariable("COOP_SHOTS"), role + ".png"));
        yield return new WaitForSecondsRealtime(1f);

        // dano: el invitado golpea, los dos ven la misma vida; el host remata
        float hp = enemy.Destroyable.HpCurr;
        Logger.LogMessage("vida antes " + enemy.Destroyable.HpCurr + "/" + hp);
        if (!host) enemy.Destroyable.GetDamaged(hp * 0.5f);
        yield return Until("dano compartido", 5, () => Mathf.Abs(enemy.Destroyable.HpCurr - hp * 0.5f) < 0.1f);
        Logger.LogMessage("vida " + enemy.Destroyable.HpCurr + "/" + hp);
        yield return new WaitForSecondsRealtime(2f);
        if (host) enemy.Destroyable.GetDamaged(hp);
        yield return Until("muerte compartida", 5, () => enemy.Destroyable.IsDestroyed);
        yield return new WaitForSecondsRealtime(5f);
        Check("sigue muerto", enemy.Destroyable.IsDestroyed);

        // encuentro cerrado: entra el host, el invitado es arrastrado adentro
        EncounterClose encounter = World.All<EncounterClose>(LocationManager.Current)
            .Where(e => !WorldState.Get(e.name) && e.GetComponentInChildren<Boss>(true) == null)
            .OrderBy(e => e.name + (Vector2)e.transform.position).First();
        Vector2 center = encounter.transform.position;
        Logger.LogMessage("encuentro " + encounter.name + " " + center);
        Player.Instance.SetPos(center + Vector2.down * 18f, Vector2.up);
        yield return new WaitForSecondsRealtime(3f);
        if (host) Player.Instance.SetPos(encounter.Collider.bounds.center, Vector2.up);
        yield return Until("encuentro en los dos", 10, () => encounter.IsRunning);
        yield return new WaitForSecondsRealtime(4f);
        for (float end = Time.realtimeSinceStartup + 40f; Time.realtimeSinceStartup < end && !WorldState.Get(encounter.name);)
        {
            // cada uno mata la mitad
            var alive = encounter.GetComponentsInChildren<Enemy>().Where(e => e.Active && !e.Destroyable.IsDestroyed)
                .OrderBy(e => World.Find(e).Id).ToList();
            Enemy victim = host ? alive.FirstOrDefault() : alive.LastOrDefault();
            if (victim != null) victim.Destroyable.GetDamaged(victim.Destroyable.HpCurr);
            yield return new WaitForSecondsRealtime(0.7f);
        }
        Check("encuentro completado", WorldState.Get(encounter.name));
        yield return new WaitForSecondsRealtime(2f);
        Check("encuentro cerrado", !encounter.IsRunning && EncounterClose.Current == null);

        // fantasma: muere el invitado, el host lo revive quedandose quieto
        GameSettings.SetInvincibility(false);
        Vector2 spot = LocationManager.AllLocationsLoaded["Overworld"].Checkpoints.First(c => c.name == GameManager.OverworldCheckpoint0).transform.position;
        Player.Instance.SetPos(spot + (host ? new Vector2(5f, 0f) : Vector2.zero), Vector2.up);
        yield return new WaitForSecondsRealtime(4f);
        if (!host) Player.Instance.Destroyable.GetDamaged(999f, "", default(Vector2), true, true);
        yield return Until("fantasma", 5, () => host ? Other.Down : Ghost.Down);
        yield return new WaitForSecondsRealtime(1f);
        if (host) Check("lejos no revive", Other.RevivedByMe == 0f);
        if (host) Player.Instance.SetPos(Other.DeathPos, Vector2.up);
        else Player.Instance.SetPos(spot + Vector2.left * 2f, Vector2.up);
        float began = Time.realtimeSinceStartup;
        // moverse adentro de la zona no interrumpe
        for (; Time.realtimeSinceStartup < began + 3.5f;)
        {
            float a = Time.realtimeSinceStartup * 3f;
            if (host) Player.Instance.SetPos(Other.DeathPos + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 1f, Vector2.up);
            yield return null;
        }
        Shot(role + "-ghost");
        Check("todavia no revivio", host ? Other.Down : Ghost.Down);
        yield return Until("revivido", 8, () => host ? !Other.Down : !Ghost.Down);
        Check("tardo 7 s", Mathf.Abs(Time.realtimeSinceStartup - began - 7f) < 1.2f, (Time.realtimeSinceStartup - began).ToString("0.0"));
        if (!host) Check("con media vida", Player.Instance.Destroyable.HpCurr == (Player.Instance.Destroyable.HpMax + 1) / 2, Player.Instance.Destroyable.HpCurr + "/" + Player.Instance.Destroyable.HpMax);
        yield return new WaitForSecondsRealtime(4f);
        // caen los dos: muerte normal
        if (!host) Player.Instance.Destroyable.GetDamaged(999f, "", default(Vector2), true, true);
        yield return new WaitForSecondsRealtime(1.5f);
        bool died = false;
        Player.Restored += () => died = true;
        if (host) Player.Instance.Destroyable.GetDamaged(999f, "", default(Vector2), true, true);
        for (float end = Time.realtimeSinceStartup + 25f; Time.realtimeSinceStartup < end && !died;)
        {
            if (UIManager.TextMessage.IsOpen) AccessTools.Method(typeof(TextMessage), "Close").Invoke(UIManager.TextMessage, null);
            yield return null;
        }
        Check("mueren los dos", died && !Ghost.Down);
        yield return Until("reaparece", 15, () => Player.Instance.Active && !Player.Instance.Destroyable.IsDestroyed);

        if (host)
        {
            yield return new WaitForSecondsRealtime(3f);
            Coop.Instance.Leave("fin");
        }
        else yield return Until("detecta desconexion", 15, () => !Coop.Instance.HasSession);
        Logger.LogMessage("FIN fallos=" + failures);
        yield return new WaitForSecondsRealtime(1f);
        Application.Quit();
    }
}
