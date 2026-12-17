using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A company's account (prototype for stage 1.5): a balance and the payments made and received.
/// Each payment carries a reference (the contract and its delivery, an order); a reference already
/// used is refused, so a delivery is paid once even if its contract asks again after a load.
/// Money paid out is kept as a negative amount (stage 4.1).
/// </summary>
public class Company : MonoBehaviour, ISaveable, IAccount
{
    [Tooltip("Balance in whole currency units.")]
    [SerializeField] long balance;

    readonly List<(string reference, long amount, double time)> payments = new();
    readonly HashSet<string> paid = new(System.StringComparer.Ordinal);

    public long Balance => balance;
    public IReadOnlyList<(string reference, long amount, double time)> Payments => payments;

    /// <summary>
    /// Credit <paramref name="amount"/> for <paramref name="reference"/> at simulated time
    /// <paramref name="time"/>. False, and nothing changes, if that reference was already paid.
    /// </summary>
    public bool Pay(string reference, long amount, double time)
    {
        if (!paid.Add(reference))
        {
            Debug.LogWarning($"{name}: payment '{reference}' was already made; refused.", this);
            return false;
        }
        balance += amount;
        payments.Add((reference, amount, time));
        return true;
    }

    /// <summary>
    /// Pay out <paramref name="amount"/> for <paramref name="reference"/>. False, and nothing
    /// changes, if the balance is short or the reference was already used.
    /// </summary>
    public bool Spend(string reference, long amount, double time)
    {
        if (amount < 0)
            throw new System.ArgumentOutOfRangeException(nameof(amount));
        if (amount > balance || paid.Contains(reference))
            return false;
        paid.Add(reference);
        balance -= amount;
        payments.Add((reference, -amount, time));
        return true;
    }

    public bool HasPaid(string reference) => paid.Contains(reference);

    public string AccountId => TryGetComponent(out SaveId entity) && !string.IsNullOrEmpty(entity.id) ? entity.id : name;

    public int StateVersion => 1;


    public void WriteState(SaveWriter w)
    {
        w.Write(balance);
        w.Write(payments.Count);
        foreach (var (reference, amount, time) in payments)
        {
            w.Write(reference);
            w.Write(amount);
            w.Write(time);
        }
    }

    public void ReadState(SaveReader r)
    {
        balance = r.ReadLong();
        payments.Clear();
        paid.Clear();
        int count = r.ReadInt();
        for (int i = 0; i < count; i++)
        {
            string reference = r.ReadString();
            long amount = r.ReadLong();
            double time = r.ReadDouble();
            payments.Add((reference, amount, time));
            paid.Add(reference);
        }
    }
}
