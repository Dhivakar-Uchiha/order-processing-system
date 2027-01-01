using System.Collections.Frozen;

namespace OrderProcessing.Platform;

/// <summary>
/// The currencies that may be used: the codes of ISO 4217 with two decimals, without the codes for funds and metals
/// (state of the list: 01/01/2027). The list is fixed here on purpose, because the small container image has no
/// culture data of .NET.
/// </summary>
public static class Currencies
{
    private static readonly FrozenSet<string> Allowed = string.Join(' ',
        "AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BMD BND BOB BRL BSD BTN BWP BYN BZD CAD CDF CHF CNY COP CRC CUP CVE CZK",
        "DKK DOP DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL HTG HUF IDR ILS INR IRR JMD KES KGS KHR KPW KYD",
        "KZT LAK LBP LKR LRD LSL MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MYR MZN NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP",
        "PKR PLN QAR RON RSD RUB SAR SBD SCR SDG SEK SGD SHP SLE SOS SRD SSP STN SVC SYP SZL THB TJS TMT TOP TRY TTD TWD TZS UAH",
        "USD UYU UZS VED VES WST XCD XCG YER ZAR ZMW ZWG")
        .Split(' ').ToFrozenSet(StringComparer.Ordinal);

    public static bool IsAllowed(string code) => Allowed.Contains(code);
}
