namespace EduFlow.Application.Domain;

public sealed class CourseSeatPlan
{
    public int CourseId { get; set; }
    public int TotalSeats { get; set; }
    public int OpenSeats { get; set; }
    public int OBCSeats { get; set; }
    public int SCSeats { get; set; }
    public int STSeats { get; set; }
    public int EWSSeats { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public Course? Course { get; set; }
}