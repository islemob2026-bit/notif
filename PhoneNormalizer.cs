using System.Text;

public class PhoneNormalizer
{
    /// <summary>
    /// Normalizes a phone number: strips non-digits, prepends country code if 10 digits (assumes US/NA).
    /// </summary>
    /// <param name="phone">The raw phone number string.</param>
    /// <returns>The normalized digit-only phone number with country code.</returns>
    public string Normalize(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return phone;

        var digits = new string(phone.Where(char.IsDigit).ToArray());

        // If 10 digits, prepend '1' (US/NA numbering plan)
        if (digits.Length == 10)
        {
            digits = "1" + digits;
        }

        return digits;
    }
}