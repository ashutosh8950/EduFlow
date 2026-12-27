using System.ComponentModel.DataAnnotations;
using EduFlow.Application.Allocation;
using EduFlow.Application.Services;

namespace EduFlow.Web.Models;

public sealed class CourseSeatPlanViewModel
{
    public int CourseId { get; set; }
    public string CourseCode { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public bool IsConfigured { get; set; }
    public bool IsLocked { get; set; }
    public byte[] RowVersion { get; set; } = [];

    [Display(Name = "Total seats")]
    [Range(0, int.MaxValue, ErrorMessage = "Total seats cannot be negative.")]
    public int TotalSeats { get; set; }

    [Display(Name = "OBC seats")]
    [Range(0, int.MaxValue, ErrorMessage = "OBC seats cannot be negative.")]
    public int OBCSeats { get; set; }

    [Display(Name = "SC seats")]
    [Range(0, int.MaxValue, ErrorMessage = "SC seats cannot be negative.")]
    public int SCSeats { get; set; }

    [Display(Name = "ST seats")]
    [Range(0, int.MaxValue, ErrorMessage = "ST seats cannot be negative.")]
    public int STSeats { get; set; }

    [Display(Name = "EWS seats")]
    [Range(0, int.MaxValue, ErrorMessage = "EWS seats cannot be negative.")]
    public int EWSSeats { get; set; }

    public int GeneralSeats => TotalSeats - OBCSeats - SCSeats - STSeats - EWSSeats;
}

public sealed class MeritReviewViewModel
{
    public long ApplicationId { get; set; }
    public byte[] RowVersion { get; set; } = [];

    [Required(ErrorMessage = "Select an applicant category.")]
    [Display(Name = "Applicant category")]
    public ApplicantCategory? Category { get; set; }

    [Required(ErrorMessage = "Enter a merit score.")]
    [Range(0, 100, ErrorMessage = "Merit score must be between 0 and 100.")]
    [Display(Name = "Merit score")]
    public decimal? MeritScore { get; set; }
}

public sealed class AllocationPageViewModel
{
    public int CourseId { get; set; }
    public string CourseCode { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public AllocationPreviewDto? Preview { get; set; }
    public IReadOnlyDictionary<long, string> ApplicantNames { get; set; } = new Dictionary<long, string>();
    public bool IsPublished { get; set; }
    public DateTimeOffset? PublishedUtc { get; set; }
    public int ExpirySweepMinutes { get; set; }
    public string? Error { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
}

public sealed record AllocationCourseViewModel(int CourseId, string Code, string Name);

public sealed record StudentAllocationPageViewModel(
    long ApplicationId,
    string Reference,
    string CourseCode,
    string CourseName,
    StudentAllocationDto? Allocation,
    string? Error,
    bool CanRespond);
