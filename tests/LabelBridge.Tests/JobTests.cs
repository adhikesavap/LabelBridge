using LabelBridge.Core;

namespace LabelBridge.Tests;

public class JobTests
{
    private static readonly JobSecret Secret = JobSecret.Generate();
    private static readonly DateTimeOffset T0 = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static Raster1Bit SmallRaster()
    {
        var r = new Raster1Bit(64, 16);
        r.FillRect(4, 4, 20, 8);
        return r;
    }

    private static PrinterProfile Printer(string id = "dock-1") => new()
    {
        Id = id, Transport = TransportKind.File, Address = Path.Combine(Path.GetTempPath(), "lb-tests"),
        MaxWidthDots = 832, MaxHeightDots = 400, MaxCopies = 5
    };

    private static (JobValidator v, FakeClock clock, InMemoryJobClaimStore claims) Validator(params PrinterProfile[] printers)
    {
        var clock = new FakeClock(T0);
        var claims = new InMemoryJobClaimStore();
        return (new JobValidator(Secret, printers.Length == 0 ? new[] { Printer() } : printers, claims, clock), clock, claims);
    }

    private static PrintJob NewJob(int copies = 1, string printer = "dock-1") =>
        PrintJobFactory.Create(SmallRaster(), printer, Secret, copies, 203, null, T0);

    [Fact]
    public void A_good_job_is_accepted_and_the_raster_comes_back_intact()
    {
        var (v, _, _) = Validator();
        var result = v.Validate(NewJob());
        Assert.True(result.IsValid, result.Message);
        Assert.Equal(SmallRaster().Data, result.Raster!.Data);
    }

    [Fact]
    public void Signatures_are_stable_and_depend_on_the_secret()
    {
        var job = NewJob();
        Assert.True(PrintJobSigner.Verify(job, Secret));
        Assert.False(PrintJobSigner.Verify(job, JobSecret.Generate()));
    }

    [Theory]
    [InlineData("copies")]
    [InlineData("printer")]
    [InlineData("expiry")]
    [InlineData("width")]
    [InlineData("jobid")]
    [InlineData("hash")]
    public void Changing_any_signed_field_is_rejected_as_a_bad_signature(string field)
    {
        var (v, _, _) = Validator(Printer(), Printer("dock-2"));
        var job = NewJob();
        var tampered = field switch
        {
            "copies" => job with { Copies = 4 },
            "printer" => job with { PrinterId = "dock-2" },
            "expiry" => job with { ExpiresAtUtc = job.ExpiresAtUtc.AddMinutes(5) },
            "width" => job with { Width = 63 },
            "jobid" => job with { JobId = Guid.NewGuid().ToString() },
            _ => job with { RasterSha256 = new string('a', 64) }
        };
        Assert.Equal(RejectionReason.BadSignature, v.Validate(tampered).Reason);
    }

    [Fact]
    public void Swapping_the_raster_bytes_is_caught_even_though_the_signature_still_verifies()
    {
        var (v, _, _) = Validator();
        var evil = new Raster1Bit(64, 16);
        evil.FillRect(0, 0, 64, 16);
        var tampered = NewJob() with { RasterBase64 = Convert.ToBase64String(evil.Data) };
        Assert.Equal(RejectionReason.RasterTampered, v.Validate(tampered).Reason);
    }

    [Fact]
    public void A_raster_with_the_wrong_length_is_rejected()
    {
        var (v, _, _) = Validator();
        var tampered = NewJob() with { RasterBase64 = Convert.ToBase64String(new byte[10]) };
        Assert.Equal(RejectionReason.RasterTampered, v.Validate(tampered).Reason);
    }

    [Fact]
    public void Expired_jobs_are_rejected()
    {
        var (v, clock, _) = Validator();
        var job = NewJob();
        clock.Now = T0.AddMinutes(3);
        Assert.Equal(RejectionReason.Expired, v.Validate(job).Reason);
    }

    [Fact]
    public void Jobs_dated_far_in_the_future_are_rejected()
    {
        var (v, _, _) = Validator();
        var job = PrintJobFactory.Create(SmallRaster(), "dock-1", Secret, 1, 203, null, T0.AddHours(1));
        Assert.Equal(RejectionReason.InvalidFormat, v.Validate(job).Reason);
    }

    [Fact]
    public void Excessive_lifetimes_are_rejected()
    {
        var (v, _, _) = Validator();
        var job = PrintJobFactory.Create(SmallRaster(), "dock-1", Secret, 1, 203, TimeSpan.FromHours(2), T0);
        Assert.Equal(RejectionReason.InvalidFormat, v.Validate(job).Reason);
    }

    [Fact]
    public void Unknown_printers_are_rejected()
    {
        var (v, _, _) = Validator();
        Assert.Equal(RejectionReason.UnknownPrinter, v.Validate(NewJob(printer: "nope")).Reason);
    }

    [Fact]
    public void A_raster_too_big_or_the_wrong_dpi_for_the_printer_is_rejected()
    {
        var (v, _, _) = Validator(Printer() with { MaxHeightDots = 8 });
        Assert.Equal(RejectionReason.GeometryMismatch, v.Validate(NewJob()).Reason);

        var (v2, _, _) = Validator();
        var wrongDpi = PrintJobFactory.Create(SmallRaster(), "dock-1", Secret, 1, 300, null, T0);
        Assert.Equal(RejectionReason.GeometryMismatch, v2.Validate(wrongDpi).Reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Out_of_range_copies_are_rejected(int copies)
    {
        var (v, _, _) = Validator();
        var job = PrintJobFactory.Create(SmallRaster(), "dock-1", Secret, 1, 203, null, T0) with { Copies = copies };
        job = job with { Signature = PrintJobSigner.Sign(job, Secret) };
        Assert.Equal(RejectionReason.InvalidCopies, v.Validate(job).Reason);
    }

    [Fact]
    public void The_same_job_cannot_print_twice()
    {
        var (v, _, _) = Validator();
        var job = NewJob();
        Assert.True(v.Validate(job).IsValid);
        Assert.Equal(RejectionReason.Duplicate, v.Validate(job).Reason);
    }

    [Fact]
    public void A_job_that_fails_another_check_does_not_use_up_its_claim()
    {
        var (v, clock, claims) = Validator();
        var job = NewJob();
        clock.Now = T0.AddMinutes(5);
        Assert.Equal(RejectionReason.Expired, v.Validate(job).Reason);
        Assert.True(claims.TryClaim(job.JobId, job.ExpiresAtUtc), "claim must still be available");
    }

    [Fact]
    public void The_file_claim_store_survives_a_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lb-claims-" + Guid.NewGuid().ToString("N"));
        try
        {
            var id = Guid.NewGuid().ToString();
            Assert.True(new FileJobClaimStore(dir).TryClaim(id, T0));
            Assert.False(new FileJobClaimStore(dir).TryClaim(id, T0)); // new instance = simulated restart
            Assert.True(new FileJobClaimStore(dir).TryClaim(Guid.NewGuid().ToString(), T0));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_file_claim_store_allows_exactly_one_winner_under_contention()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lb-claims-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileJobClaimStore(dir);
            var id = Guid.NewGuid().ToString();
            var wins = 0;
            Parallel.For(0, 32, _ => { if (store.TryClaim(id, T0)) Interlocked.Increment(ref wins); });
            Assert.Equal(1, wins);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Garbage_input_is_rejected_not_thrown()
    {
        var (v, _, _) = Validator();
        Assert.Equal(RejectionReason.InvalidFormat, v.Validate(null).Reason);
        Assert.Equal(RejectionReason.InvalidFormat, v.Validate(new PrintJob()).Reason);
        Assert.Equal(RejectionReason.InvalidFormat, v.Validate(NewJob() with { Version = "9" }).Reason);
    }

    [Fact]
    public void Secrets_must_be_long_enough_and_round_trip()
    {
        Assert.Throws<ArgumentException>(() => new JobSecret(new byte[8]));
        var s = JobSecret.Generate();
        Assert.True(PrintJobSigner.Verify(NewJobWith(s), JobSecret.FromBase64(s.ToBase64())));
    }

    private static PrintJob NewJobWith(JobSecret s) => PrintJobFactory.Create(SmallRaster(), "dock-1", s);

    [Fact]
    public void Printer_ids_with_separators_are_refused_at_creation()
    {
        Assert.Throws<ArgumentException>(() => PrintJobFactory.Create(SmallRaster(), "a|b", Secret));
    }

    // ---- end to end through the service ----

    [Fact]
    public async Task Service_prints_a_valid_job_to_a_file_and_refuses_the_replay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lb-out-" + Guid.NewGuid().ToString("N"));
        try
        {
            var printer = Printer() with { Address = dir };
            var validator = new JobValidator(Secret, new[] { printer }, new InMemoryJobClaimStore());
            var service = new LabelPrintService(validator);
            var label = LabelDefinition.FromJson("""
                { "size": { "widthInches": 3, "heightInches": 1 },
                  "elements": [ { "type": "text", "x": 8, "y": 8, "text": "{t}" },
                                { "type": "barcode", "x": 8, "y": 60, "data": "{c}" } ] }
                """);
            var raster = LabelRasterizer.Render(label, new Dictionary<string, string> { ["t"] = "Demo", ["c"] = "DEMO-1" });
            var job = PrintJobFactory.Create(raster, "dock-1", Secret, copies: 2);

            var first = await service.PrintAsync(job);
            Assert.Equal(PrintStatus.Printed, first.Status);
            var files = Directory.GetFiles(dir, "*.zpl");
            Assert.Single(files);
            var zpl = File.ReadAllText(files[0]);
            Assert.Contains("^PQ2", zpl);
            Assert.Contains("^GFA,", zpl);

            var second = await service.PrintAsync(job);
            Assert.Equal(PrintStatus.Rejected, second.Status);
            Assert.Equal(RejectionReason.Duplicate, second.Reason);
            Assert.Single(Directory.GetFiles(dir, "*.zpl"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Service_does_not_print_a_rejected_job()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lb-out-" + Guid.NewGuid().ToString("N"));
        var printer = Printer() with { Address = dir };
        var service = new LabelPrintService(new JobValidator(Secret, new[] { printer }, new InMemoryJobClaimStore()));
        var job = NewJob() with { Copies = 3 }; // tampered after signing
        var result = await service.PrintAsync(job);
        Assert.Equal(PrintStatus.Rejected, result.Status);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task A_printer_failure_is_reported_and_the_job_stays_used()
    {
        var printer = Printer();
        var claims = new InMemoryJobClaimStore();
        var service = new LabelPrintService(new JobValidator(Secret, new[] { printer }, claims, new FakeClock(T0)), _ => new ThrowingTransport());
        var job = NewJob();
        var result = await service.PrintAsync(job);
        Assert.Equal(PrintStatus.PrinterError, result.Status);
        Assert.False(claims.TryClaim(job.JobId, job.ExpiresAtUtc)); // fail closed: no accidental double print
    }

    private sealed class ThrowingTransport : IPrintTransport
    {
        public Task SendAsync(PrinterProfile printer, string zpl, CancellationToken cancellationToken = default) =>
            throw new IOException("printer offline");
    }
}
