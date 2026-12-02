using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace EcommerceAPI.Services;

public sealed record OrderConfirmationEmailItem(
    string ProductName,
    string? ImageUrl,
    decimal Price,
    decimal DiscountedPrice,
    decimal PlatformFee,
    int Quantity,
    decimal LineTotal);

public sealed record OrderConfirmationEmail(
    string RecipientEmail,
    int OrderId,
    string InvoiceNumber,
    DateTime OrderDate,
    string OrderStatus,
    decimal TotalAmount,
    IReadOnlyList<OrderConfirmationEmailItem> Items);

public sealed record OrderEmailSendResult(bool Sent, string? ErrorMessage);

public sealed class OrderConfirmationEmailService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OrderConfirmationEmailService> _logger;

    public OrderConfirmationEmailService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<OrderConfirmationEmailService> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<OrderEmailSendResult> SendAsync(OrderConfirmationEmail email)
    {
        if (!_configuration.GetValue<bool>("SendGrid:Enabled"))
        {
            _logger.LogInformation(
                "SendGrid order confirmation emails are disabled; email for order {OrderId} was not sent.",
                email.OrderId);
            return new OrderEmailSendResult(false, "Order email notifications are disabled.");
        }

        var apiKey = _configuration["SendGrid:ApiKey"];
        var fromEmail = _configuration["SendGrid:FromEmail"];
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(fromEmail))
        {
            _logger.LogWarning(
                "SendGrid is not configured; order confirmation email for order {OrderId} was not sent.",
                email.OrderId);
            return new OrderEmailSendResult(false, "SendGrid API key or verified sender email is missing.");
        }

        if (string.IsNullOrWhiteSpace(email.RecipientEmail))
        {
            _logger.LogError(
                "No recipient email is available for order {OrderId}; order confirmation email was not sent.",
                email.OrderId);
            return new OrderEmailSendResult(false, "No email address is associated with the signed-in account.");
        }

        var fromName = _configuration["SendGrid:FromName"];
        var payload = new
        {
            personalizations = new[]
            {
                new
                {
                    to = new[] { new { email = email.RecipientEmail } },
                    subject = $"Order confirmation #{email.OrderId}"
                }
            },
            from = new
            {
                email = fromEmail,
                name = string.IsNullOrWhiteSpace(fromName) ? "Ecommerce Store" : fromName
            },
            content = new[]
            {
                new { type = "text/plain", value = BuildTextBody(email) },
                new { type = "text/html", value = BuildHtmlBody(email) }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        try
        {
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var errorMessage = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden =>
                        "SendGrid rejected its API key. Check that the key is active and has Mail Send permission.",
                    System.Net.HttpStatusCode.BadRequest =>
                        "SendGrid rejected the email request. Check that the sender address is verified.",
                    _ => $"SendGrid could not accept the email (HTTP {(int)response.StatusCode})."
                };
                _logger.LogError(
                    "SendGrid rejected the order confirmation email for order {OrderId} with status {StatusCode}: {ErrorMessage}",
                    email.OrderId,
                    response.StatusCode,
                    errorMessage);
                return new OrderEmailSendResult(false, errorMessage);
            }

            return new OrderEmailSendResult(true, null);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "SendGrid request failed for order {OrderId}.", email.OrderId);
            return new OrderEmailSendResult(false, "Unable to connect to SendGrid. Check backend network access.");
        }
        catch (TaskCanceledException exception)
        {
            _logger.LogError(exception, "SendGrid request timed out for order {OrderId}.", email.OrderId);
            return new OrderEmailSendResult(false, "SendGrid did not respond before the request timed out.");
        }
    }

    private static string BuildTextBody(OrderConfirmationEmail email)
    {
        var currency = CultureInfo.GetCultureInfo("en-IN");
        var body = new StringBuilder()
            .AppendLine($"Order confirmation #{email.OrderId}")
            .AppendLine($"Invoice: {email.InvoiceNumber}")
            .AppendLine($"Order date: {email.OrderDate:yyyy-MM-dd HH:mm} UTC")
            .AppendLine($"Status: {email.OrderStatus}")
            .AppendLine();

        foreach (var item in email.Items)
        {
            body.AppendLine(item.ProductName)
                .AppendLine($"Price: {item.Price.ToString("C", currency)}")
                .AppendLine($"Discounted price: {item.DiscountedPrice.ToString("C", currency)}")
            .AppendLine($"Platform fee per item: {item.PlatformFee.ToString("C", currency)}")
            .AppendLine($"Platform fee for quantity: {(item.PlatformFee * item.Quantity).ToString("C", currency)}")
                .AppendLine($"Quantity: {item.Quantity}")
                .AppendLine($"Line total: {item.LineTotal.ToString("C", currency)}")
                .AppendLine();
        }

        body.AppendLine($"Items subtotal: {email.Items.Sum(item => item.DiscountedPrice * item.Quantity).ToString("C", currency)}")
            .AppendLine($"Platform fees: {email.Items.Sum(item => item.PlatformFee * item.Quantity).ToString("C", currency)}")
            .Append($"Order total: {email.TotalAmount.ToString("C", currency)}");
        return body.ToString();
    }

    private static string BuildHtmlBody(OrderConfirmationEmail email)
    {
        var html = new StringBuilder(4096);
        var currency = CultureInfo.GetCultureInfo("en-IN");
        html.Append("<!doctype html><html><body style=\"margin:0;padding:0;background-color:#f2f6f5;font-family:Arial,Helvetica,sans-serif;color:#263532\">")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#f2f6f5\" style=\"width:100%;background-color:#f2f6f5\"><tr><td align=\"center\" style=\"padding:28px 12px\">")
            .Append("<table role=\"presentation\" width=\"680\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#ffffff\" style=\"width:100%;max-width:680px;background-color:#ffffff;border:1px solid #d8e5e1;border-radius:12px;border-collapse:separate;overflow:hidden\">")
            .Append("<tr><td bgcolor=\"#173b36\" style=\"padding:30px 32px;background-color:#173b36;border-bottom:4px solid #e3a64b\">")
            .Append("<p style=\"margin:0 0 10px;color:#c5ded7;font-size:12px;font-weight:bold;letter-spacing:2px\">K&amp;D ECOMMERCE</p>")
            .Append("<h1 style=\"margin:0;color:#ffffff;font-size:26px;line-height:1.3\">Thanks for your order!</h1>")
            .Append("<p style=\"margin:8px 0 0;color:#e3efec;font-size:14px;line-height:1.5\">We have received your order and are getting it ready.</p>")
            .Append("</td></tr><tr><td style=\"padding:24px 28px 10px\">")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"8\" border=\"0\" style=\"width:100%;border-collapse:separate\">")
            .Append("<tr><td width=\"50%\" valign=\"top\" style=\"padding:14px 16px;border:1px solid #dce8e4;border-radius:8px\">")
            .Append("<p style=\"margin:0 0 6px;color:#6b7d78;font-size:11px;font-weight:bold;letter-spacing:1px\">ORDER NUMBER</p>")
            .Append("<p style=\"margin:0;color:#173b36;font-size:18px;font-weight:bold\">#").Append(email.OrderId).Append("</p>")
            .Append("<p style=\"margin:12px 0 0;color:#6b7d78;font-size:12px\">INVOICE</p>")
            .Append("<p style=\"margin:3px 0 0;color:#263532;font-size:14px;font-weight:bold\">").Append(HtmlEncoder.Default.Encode(email.InvoiceNumber)).Append("</p>")
            .Append("</td><td width=\"50%\" valign=\"top\" style=\"padding:14px 16px;border:1px solid #dce8e4;border-radius:8px\">")
            .Append("<p style=\"margin:0 0 6px;color:#6b7d78;font-size:11px;font-weight:bold;letter-spacing:1px\">ORDER STATUS</p>")
            .Append("<span style=\"display:inline-block;padding:6px 12px;background-color:#fff4d8;border:1px solid #f0d48c;border-radius:16px;color:#795511;font-size:13px;font-weight:bold\">")
            .Append(HtmlEncoder.Default.Encode(email.OrderStatus)).Append("</span>")
            .Append("<p style=\"margin:12px 0 0;color:#6b7d78;font-size:12px\">PLACED ON</p>")
            .Append("<p style=\"margin:3px 0 0;color:#263532;font-size:14px;font-weight:bold\">")
            .Append(email.OrderDate.ToString("dd MMM yyyy, hh:mm tt 'UTC'", CultureInfo.InvariantCulture))
            .Append("</p></td></tr></table></td></tr>")
            .Append("<tr><td style=\"padding:12px 28px 28px\">")
            .Append("<h2 style=\"margin:0 0 14px;color:#173b36;font-size:18px\">Order summary</h2>")
            .Append("<table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"width:100%;border-collapse:collapse;border:1px solid #cbdcd6\">")
            .Append("<thead><tr bgcolor=\"#edf5f2\" style=\"background-color:#edf5f2\">")
            .Append("<th align=\"left\" style=\"padding:11px 10px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Product</th>")
            .Append("<th align=\"right\" style=\"padding:11px 10px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Price</th>")
            .Append("<th align=\"right\" style=\"padding:11px 10px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Discounted</th>")
            .Append("<th align=\"right\" style=\"padding:11px 10px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Platform fee</th>")
            .Append("<th align=\"center\" style=\"padding:11px 8px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Qty</th>")
            .Append("<th align=\"right\" style=\"padding:11px 10px;border:1px solid #cbdcd6;color:#31564d;font-size:12px\">Total</th>")
            .Append("</tr></thead><tbody>");

        foreach (var item in email.Items)
        {
            var imageUrl = item.ImageUrl;
            html.Append("<tr bgcolor=\"#ffffff\" style=\"background-color:#ffffff\"><td style=\"padding:10px;border:1px solid #dce8e4\">")
                .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td width=\"58\" valign=\"middle\" style=\"width:58px;padding-right:10px\">");
            if (IsEmailAccessibleImage(imageUrl))
            {
                html.Append("<img src=\"")
                    .Append(HtmlEncoder.Default.Encode(imageUrl!))
                    .Append("\" alt=\"")
                    .Append(HtmlEncoder.Default.Encode(item.ProductName))
                    .Append("\" width=\"52\" height=\"52\" style=\"display:block;width:52px;height:52px;border:1px solid #dce8e4;border-radius:6px;object-fit:cover\">");
            }
            else
            {
                html.Append("<table role=\"presentation\" width=\"52\" height=\"52\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#eaf2ef\" style=\"width:52px;height:52px;background-color:#eaf2ef;border:1px solid #dce8e4;border-radius:6px\"><tr><td align=\"center\" style=\"color:#52776d;font-size:10px;font-weight:bold\">ITEM</td></tr></table>");
            }

            html.Append("</td><td valign=\"middle\" style=\"color:#263532;font-size:13px;font-weight:bold;line-height:1.4\">")
                .Append(HtmlEncoder.Default.Encode(item.ProductName))
                .Append("</td></tr></table></td><td align=\"right\" style=\"padding:10px;border:1px solid #dce8e4;color:#75827f;font-size:12px;text-decoration:line-through\">")
                .Append(item.Price.ToString("C", currency))
                .Append("</td><td align=\"right\" style=\"padding:10px;border:1px solid #dce8e4;color:#18734d;font-size:13px;font-weight:bold\">")
                .Append(item.DiscountedPrice.ToString("C", currency))
                .Append("</td><td align=\"right\" style=\"padding:10px;border:1px solid #dce8e4;color:#52645f;font-size:12px\">")
                .Append((item.PlatformFee * item.Quantity).ToString("C", currency))
                .Append("</td><td align=\"center\" style=\"padding:10px 8px;border:1px solid #dce8e4;color:#263532;font-size:13px\">")
                .Append(item.Quantity)
                .Append("</td><td align=\"right\" style=\"padding:10px;border:1px solid #dce8e4;color:#173b36;font-size:13px;font-weight:bold\">")
                .Append(item.LineTotal.ToString("C", currency))
                .Append("</td></tr>");
        }

        var itemsSubtotal = email.Items.Sum(item => item.DiscountedPrice * item.Quantity);
        var platformFeeTotal = email.Items.Sum(item => item.PlatformFee * item.Quantity);
        return html.Append("</tbody></table>")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"width:100%;margin-top:16px;border:1px solid #cbdcd6;border-collapse:collapse\">")
            .Append("<tr><td style=\"padding:9px 14px;color:#52645f;font-size:13px\">Items subtotal</td><td align=\"right\" style=\"padding:9px 14px;color:#263532;font-size:13px\">")
            .Append(itemsSubtotal.ToString("C", currency))
            .Append("</td></tr><tr bgcolor=\"#f2f7f5\" style=\"background-color:#f2f7f5\"><td style=\"padding:9px 14px;color:#52645f;font-size:13px\">Platform fees</td><td align=\"right\" style=\"padding:9px 14px;color:#263532;font-size:13px\">")
            .Append(platformFeeTotal.ToString("C", currency))
            .Append("</td></tr><tr><td style=\"padding:13px 14px;border-top:1px solid #cbdcd6;color:#173b36;font-size:15px;font-weight:bold\">Order total</td><td align=\"right\" style=\"padding:13px 14px;border-top:1px solid #cbdcd6;color:#173b36;font-size:19px;font-weight:bold\">")
            .Append(email.TotalAmount.ToString("C", currency))
            .Append("</td></tr></table>")
            .Append("<p style=\"margin:24px 0 0;color:#6b7d78;font-size:13px;line-height:1.6\">Thank you for shopping with K&amp;D Ecommerce. We appreciate your order.</p>")
            .Append("</td></tr><tr><td align=\"center\" bgcolor=\"#f7faf9\" style=\"padding:14px;border-top:1px solid #e0eae7;background-color:#f7faf9;color:#83918d;font-size:11px\">This is an automated order confirmation email.</td></tr>")
            .Append("</table></td></tr></table></body></html>")
            .ToString();
    }

    private static bool IsEmailAccessibleImage(string? imageUrl)
    {
        return Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            !uri.IsLoopback &&
            !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }
}
