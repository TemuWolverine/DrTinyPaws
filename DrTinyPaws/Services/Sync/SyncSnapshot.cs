using System;
using System.Collections.Generic;
using DrTinyPaws.Models;

namespace DrTinyPaws.Services.Sync;

public class SyncSnapshot
{
    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = string.Empty;
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public List<Medication> Medications { get; set; } = [];
    public List<MedicationIntake> Intakes { get; set; } = [];
    public List<DoseGroup> DoseGroups { get; set; } = [];
}

