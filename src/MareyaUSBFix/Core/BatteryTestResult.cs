using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MareyaUSBFix.Core
{
    /// <summary>Une mesure de la batterie. Les valeurs que la batterie ne donne pas sont null.</summary>
    public sealed class BatterySample
    {
        /// <summary>Secondes depuis que le chargeur est débranché.</summary>
        public double Second { get; set; }
        public double Percent { get; set; }
        /// <summary>Puissance fournie (mW).</summary>
        public double? RateMw { get; set; }
        public double? Millivolts { get; set; }

        public override string ToString() => string.Join(";", new[] { Second, Percent, RateMw ?? -1, Millivolts ?? -1 }.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))) + ";.";

        /// <summary>null si la ligne est incomplète (coupure pendant l'écriture).</summary>
        public static BatterySample Parse(string line)
        {
            var p = (line ?? "").Split(';');
            if (p.Length != 5 || p[4] != ".") return null;
            var v = new double[4];
            for (int i = 0; i < 4; i++) if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
            return new BatterySample { Second = v[0], Percent = v[1], RateMw = v[2] < 0 ? (double?)null : v[2], Millivolts = v[3] < 0 ? (double?)null : v[3] };
        }
    }

    public enum BatteryTestVerdict { Inconclusive, Good, Weak, Bad }

    /// <summary>
    /// Conclusion du test réel. La « santé » lue dans la batterie est seulement ce que sa puce déclare ;
    /// ici on juge ce que la batterie fournit vraiment quand le PC travaille.
    /// </summary>
    public sealed class BatteryTestResult
    {
        public DateTime Time { get; set; } = DateTime.Now;
        public BatteryTestVerdict Verdict { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public TimeSpan Duration { get; set; }
        public double StartPercent { get; set; }
        public double EndPercent { get; set; }
        /// <summary>Énergie réellement fournie (mWh).</summary>
        public double? DeliveredMwh { get; set; }
        /// <summary>Capacité mesurée (mWh), seulement après une longue décharge.</summary>
        public double? MeasuredMwh { get; set; }
        public int? MeasuredHealth { get; set; }
        /// <summary>Baisse de tension quand le PC se met à travailler (%).</summary>
        public double? VoltageDrop { get; set; }
        /// <summary>Autonomie estimée, PC à fond.</summary>
        public TimeSpan? FullLoadRuntime { get; set; }
        public bool PowerCut { get; set; }

        /// <summary>« 10 min » ou « 45 s ».</summary>
        public static string Text(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalSeconds} s";

        /// <param name="declaredMwh">capacité pleine déclarée par la batterie (0 = inconnue)</param>
        /// <param name="designMwh">capacité d'origine (0 = inconnue)</param>
        /// <param name="powerCut">le PC s'est éteint pendant le test</param>
        public static BatteryTestResult Evaluate(IList<BatterySample> samples, long declaredMwh, long designMwh, bool powerCut)
        {
            var r = new BatteryTestResult { PowerCut = powerCut };
            if (samples.Count == 0)
            {
                r.Verdict = powerCut ? BatteryTestVerdict.Bad : BatteryTestVerdict.Inconclusive;
                r.Title = powerCut ? "La batterie n'alimente pas l'ordinateur" : "Test non réalisé";
                r.Detail = powerCut ? "L'ordinateur s'est éteint dès que le chargeur a été débranché. Essayez-la dans un autre PC du même modèle pour écarter une panne du PC." : "Le chargeur n'a pas été débranché.";
                return r;
            }
            var first = samples[0]; var last = samples[samples.Count - 1];
            r.Duration = TimeSpan.FromSeconds(last.Second - first.Second);
            r.StartPercent = first.Percent; r.EndPercent = last.Percent;
            double lost = first.Percent - last.Percent;

            double energy = 0, known = 0, biggestFall = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                double dt = samples[i].Second - samples[i - 1].Second;
                if (samples[i].RateMw > 0) { energy += samples[i].RateMw.Value * dt / 3600; known += dt; }
                if (dt <= 15) biggestFall = Math.Max(biggestFall, samples[i - 1].Percent - samples[i].Percent);
            }
            if (r.Duration.TotalSeconds > 0 && known >= r.Duration.TotalSeconds * 0.8) r.DeliveredMwh = energy;
            if (first.Millivolts > 1000)
            {
                var loaded = samples.Skip(1).Where(s => s.Second - first.Second <= 120 && s.Millivolts > 1000).Select(s => s.Millivolts.Value).ToList();
                if (loaded.Count > 0) r.VoltageDrop = Math.Max(0, (first.Millivolts.Value - loaded.Min()) * 100 / first.Millivolts.Value);
            }
            if (lost >= 3) r.FullLoadRuntime = TimeSpan.FromSeconds(r.Duration.TotalSeconds * 100 / lost);
            double? capacity = r.DeliveredMwh.HasValue && lost >= 8 ? r.DeliveredMwh * 100 / lost : null;
            if (lost >= 50 && capacity.HasValue)
            {
                r.MeasuredMwh = capacity;
                if (designMwh > 0) r.MeasuredHealth = (int)Math.Min(100, Math.Round(capacity.Value * 100 / designMwh));
            }

            void Set(BatteryTestVerdict v, string title, string detail) { r.Verdict = v; r.Title = title; r.Detail = detail; }
            string at = $"{last.Percent:0} %";
            if (powerCut && last.Percent > 10)
                Set(BatteryTestVerdict.Bad, "L'ordinateur s'est éteint : batterie défectueuse ou incompatible",
                    $"Coupure au bout de {Text(r.Duration)}, alors que la batterie annonçait encore {at}. Essayez-la dans un autre PC du même modèle pour écarter une panne du PC.");
            else if (biggestFall >= 10)
                Set(BatteryTestVerdict.Bad, "Batterie défectueuse : la charge s'effondre", $"Elle a perdu {biggestFall:0} points d'un seul coup pendant le test.");
            else if (r.FullLoadRuntime?.TotalMinutes < 12 && lost >= 5)
                Set(BatteryTestVerdict.Bad, "La batterie se vide beaucoup trop vite", $"{lost:0} % perdus en {Text(r.Duration)} : environ {Text(r.FullLoadRuntime.Value)} d'autonomie, PC à fond.");
            else if (r.MeasuredHealth < 60)
                Set(BatteryTestVerdict.Bad, $"Capacité réelle : {r.MeasuredHealth} % seulement", $"Elle a fourni l'équivalent de {capacity / 1000:0.0} Wh pour une charge complète, sur {designMwh / 1000.0:0.0} Wh d'origine.");
            else if (biggestFall >= 5)
                Set(BatteryTestVerdict.Weak, "Batterie à surveiller : la charge baisse par à-coups", $"Elle a perdu {biggestFall:0} points d'un seul coup. Refaites une charge complète, puis le test.");
            else if (r.MeasuredHealth < 80)
                Set(BatteryTestVerdict.Weak, $"Batterie usée : {r.MeasuredHealth} % de capacité réelle", $"Mesurée pendant une décharge de {Text(r.Duration)}.");
            else if (!r.MeasuredHealth.HasValue && capacity.HasValue && declaredMwh > 0 && capacity < declaredMwh * 0.7)
                Set(BatteryTestVerdict.Weak, "La batterie se vide plus vite qu'elle ne l'annonce", $"Elle déclare {declaredMwh / 1000.0:0.0} Wh, mais le test en indique environ {capacity / 1000:0.0}. Faites la décharge complète pour confirmer.");
            else if (r.VoltageDrop >= 12)
                Set(BatteryTestVerdict.Weak, "Batterie fragile sous charge", $"Sa tension chute de {r.VoltageDrop:0} % dès que l'ordinateur travaille : elle risque de couper.");
            else if (r.MeasuredHealth.HasValue)
                Set(BatteryTestVerdict.Good, $"Bonne batterie : {r.MeasuredHealth} % de capacité mesurée", $"Mesurée pendant une décharge de {Text(r.Duration)}.");
            else if (r.Duration.TotalMinutes < 5)
                Set(BatteryTestVerdict.Inconclusive, "Test trop court pour conclure", $"Aucun problème en {Text(r.Duration)}. Il faut au moins 5 minutes.");
            else
                Set(BatteryTestVerdict.Good, "La batterie tient la charge",
                    $"Elle a alimenté l'ordinateur à fond pendant {Text(r.Duration)} sans faiblir ({first.Percent:0} % → {at}). Sa capacité exacte demande une décharge complète.");
            return r;
        }
    }
}
