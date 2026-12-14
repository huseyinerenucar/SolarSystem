using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The player's company account (prototype for stage 1.5): a balance and the payments made.
/// Each payment carries a reference (the contract and its delivery); a reference already paid
/// is refused, so a delivery is paid once even if its contract asks again after a load.
/// </summary>
public class Company : MonoBehaviour, ISaveable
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

    public bool HasPaid(string reference) => paid.Contains(reference);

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
