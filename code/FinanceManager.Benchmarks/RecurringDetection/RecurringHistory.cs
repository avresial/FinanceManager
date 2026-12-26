using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Benchmarks.RecurringDetection;

/// <summary>Generated expense histories over the 37 months detection reads. The same seed always gives the same history.</summary>
internal static class RecurringHistory
{
    public static readonly DateTime AsOf = new(2026, 7, 29);

    private static readonly string[] _syllables =
        ["ba", "ro", "mi", "ket", "lan", "do", "vi", "sor", "pel", "nu", "tar", "gri", "fo", "zen", "kal", "ush"];

    private static int Days => (AsOf - RecurringYearlyHistory.LoadFrom(AsOf)).Days;

    /// <summary>A household: subscriptions, bills and yearly fees, fewer in a small history, and otherwise shopping at 60 shops.</summary>
    public static List<RecurringEntry> Typical(int count, int seed)
    {
        var random = new Random(seed);
        var entries = new List<RecurringEntry>();
        void Add(string merchant, DateTime date, decimal amount) => entries.Add(new(merchant, date, amount, entries.Count + 1));

        for (var subscription = 0; subscription < Math.Min(10, count / 100); subscription++)
        {
            var (merchant, price, changesAt) = (Name(random), random.Next(500, 9_000) / 100m, random.Next(5, 60));
            for (var month = 0; month < 37; month++)
                Add(merchant, AsOf.AddDays(-subscription * 2).AddMonths(-month), month < changesAt ? price : Math.Round(price * 0.85m, 2));
        }

        for (var bill = 0; bill < Math.Min(4, count / 250); bill++)
        {
            var merchant = Name(random);
            for (var month = 0; month < 37; month++)
                Add(merchant, AsOf.AddDays(-bill * 3).AddMonths(-month), random.Next(9_000, 14_000) / 100m);
        }

        for (var fee = 0; fee < Math.Min(3, count / 300); fee++)
        {
            var merchant = Name(random);
            for (var year = 0; year < 3; year++) Add(merchant, AsOf.AddDays(-20 * fee).AddYears(-year), 180m + fee * 40m);
        }

        var shops = Enumerable.Range(0, 60).Select(_ => Name(random)).ToList();
        while (entries.Count < count)
            Add(shops[(int)(shops.Count * Math.Pow(random.NextDouble(), 2))], RandomDate(random, Days), random.Next(300, 30_000) / 100m);

        return entries;
    }

    /// <summary>Only irregular purchases: 40 shops with amounts so different that most purchases start a group of their own.</summary>
    public static List<RecurringEntry> RandomShopping(int count, int seed)
    {
        var random = new Random(seed);
        var shops = Enumerable.Range(0, 40).Select(_ => Name(random)).ToList();
        return Enumerable.Range(1, count)
            .Select(id => new RecurringEntry(shops[random.Next(shops.Count)], RandomDate(random, 760), random.Next(100, 100_000) / 100m, id))
            .ToList();
    }

    /// <summary>Random shopping where a bank adds a reference number to every name, so that no two names are equal.</summary>
    public static List<RecurringEntry> UniqueNames(int count, int seed)
    {
        var random = new Random(seed);
        return RandomShopping(count, seed).Select(x => x with { Merchant = $"{x.Merchant} ref {random.Next(1_000_000):D6}" }).ToList();
    }

    /// <summary>
    /// Purchases at 400 merchants whose names differ only in a number, so that most of them count as the same merchant, and
    /// with them most of the history is analysed again for every yearly-looking charge (#1449).
    /// </summary>
    public static List<RecurringEntry> LookAlikeNames(int count, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(1, count)
            .Select(id =>
            {
                var merchant = random.Next(1, 401);
                var amount = (10 + merchant % 90) * (50 + random.Next(100)) / 100m + random.Next(100) / 100m;
                return new RecurringEntry($"Merchant {merchant}", RandomDate(random, Days), amount, id);
            })
            .ToList();
    }

    /// <summary>
    /// A small history of anything that decides how payments are grouped: names around the similarity threshold, every cadence, moved
    /// dates, price changes and returns, plans side by side, same-day payments, three currencies and entries in no particular order.
    /// </summary>
    public static List<RecurringEntry> Mixed(int seed)
    {
        var random = new Random(seed);
        var entries = new List<RecurringEntry>();
        void Add(string merchant, DateTime date, decimal amount, string currency)
        {
            entries.Add(new(merchant, date, amount, entries.Count + 1) { Currency = currency });
            // Split or charged twice on one day.
            if (random.Next(25) == 0) entries.Add(new(merchant, date.AddHours(random.Next(12)), amount, entries.Count + 1) { Currency = currency });
        }

        var names = new List<string>();
        for (var i = random.Next(1, 5); i > 0; i--)
        {
            names.Add(random.Next(20) switch { 0 => "--- ", 1 => string.Concat(Enumerable.Repeat(Name(random), 15)), _ => Name(random) });
            for (var variant = random.Next(5); variant > 0; variant--) names.Add(Misspell(names[random.Next(names.Count)], random));
        }

        string AnyName() => names[random.Next(names.Count)];
        string AnyCurrency() => random.Next(4) switch { 0 => "EUR", 1 => "USD", _ => "PLN" };

        for (var series = random.Next(6); series > 0; series--)
        {
            var (merchant, currency, cadence) = (AnyName(), AnyCurrency(), (RecurringCadence)random.Next(4));
            var price = random.Next(400, 40_000) / 100m;
            var (oldPrice, varies, jitter, changes) = (price, random.Next(4) == 0, random.Next(4), random.Next(3) == 0 ? 6 : 15);
            var date = AsOf.AddDays(-random.Next(1_300));
            for (var charge = random.Next(1, 40); charge > 0 && date <= AsOf; charge--)
            {
                Add(random.Next(15) == 0 ? AnyName() : merchant, date.AddDays(random.Next(-jitter, jitter + 1)), varies ? Math.Round(price * random.Next(94, 107) / 100m, 2) : price, currency);
                if (random.Next(changes) == 0) price = random.Next(3) == 0 ? oldPrice : Math.Round(price * random.Next(45, 220) / 100m, 2);
                date = cadence.Advance(date);
            }
        }

        // A yearly fee whose latest price only the charges from before the last 25 months tie to its old one.
        if (random.Next(4) == 0)
        {
            var (merchant, latest, price) = (AnyName(), AsOf.AddDays(-random.Next(400)), random.Next(5_000, 40_000) / 100m);
            var changesAt = random.Next(3);
            for (var year = 0; year < 4; year++)
                Add(merchant, latest.AddYears(-year).AddDays(random.Next(3)), year <= changesAt ? Math.Round(price * 1.3m, 2) : price, "PLN");
        }

        for (var purchase = random.Next(2) == 0 ? 0 : random.Next(120); purchase > 0; purchase--)
            Add(AnyName(), RandomDate(random, 1_200), random.Next(2) == 0 ? random.Next(1, 20) * 10m : random.Next(300, 30_000) / 100m, AnyCurrency());

        var shuffled = entries.ToArray();
        random.Shuffle(shuffled);
        return [.. shuffled];
    }

    private static string Misspell(string name, Random random)
    {
        var characters = name.ToList();
        for (var edits = random.Next(1, Math.Max(2, name.Length / 3)); edits > 0; edits--)
        {
            var position = random.Next(characters.Count);
            var character = "abcxyz019 -*Ż"[random.Next(13)];
            switch (random.Next(4))
            {
                case 0: characters.Insert(position, character); break;
                case 1 when characters.Count > 1: characters.RemoveAt(position); break;
                case 2: characters[position] = char.ToUpperInvariant(characters[position]); break;
                default: characters[position] = character; break;
            }
        }

        return string.Concat(characters);
    }

    private static DateTime RandomDate(Random random, int days) => AsOf.AddDays(-random.Next(days));

    private static string Name(Random random)
    {
        string Word() => string.Concat(Enumerable.Range(0, random.Next(2, 5)).Select(_ => _syllables[random.Next(_syllables.Length)]));
        return $"{Word()} {Word()} {Word()}";
    }
}