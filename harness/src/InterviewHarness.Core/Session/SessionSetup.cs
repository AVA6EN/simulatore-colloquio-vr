using System;
using InterviewHarness.Config;
using InterviewHarness.Exchange;

namespace InterviewHarness.Session
{
    /// <summary>Le scelte che definiscono un colloquio: chi è lo studente, per quale posizione, con quale recruiter.</summary>
    public class SessionSetup
    {
        public const int MaxCvLength = 12000;

        public StudentProfile Student { get; set; } = new StudentProfile();
        public JobPosition Position { get; set; } = new JobPosition();
        public RecruiterPersona Persona { get; set; } = new RecruiterPersona();
        public DifficultyLevel Difficulty { get; set; } = new DifficultyLevel();

        public static SessionSetup FromIds(HarnessConfig config, string studentId, string positionId, string recruiterId, string difficultyId) =>
            new SessionSetup
            {
                Student = config.LoadStudent(studentId),
                Position = config.LoadPosition(positionId),
                Persona = config.GetPersona(recruiterId),
                Difficulty = config.GetDifficulty(difficultyId),
            };

        public static SessionSetup FromMessage(HarnessConfig config, SessionStart start)
        {
            if (start.StudentProfile == null)
                return FromIds(config, start.StudentProfileId, start.PositionId, start.RecruiterId, start.Difficulty);
            if (start.Version == ExchangeVocabulary.LegacyVersion || !string.IsNullOrEmpty(start.StudentProfileId))
                throw new HarnessException("Per il CV inserito usa student_profile nel formato 0.2, senza student_profile_id.");
            return FromProfile(config, start, new StudentProfile
            {
                FirstName = start.StudentProfile.FirstName,
                Course = start.StudentProfile.Course,
                Cv = start.StudentProfile.Cv,
            });
        }

        public static SessionSetup FromProfile(HarnessConfig config, SessionStart start, StudentProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            string cv = (profile.Cv ?? "").Trim();
            if (cv.Length == 0) throw new HarnessException("Inserisci il testo del CV.");
            if (cv.Length > MaxCvLength)
                throw new HarnessException($"Il CV può contenere al massimo {MaxCvLength} caratteri.");

            return new SessionSetup
            {
                Student = new StudentProfile
                {
                    Id = profile.Id,
                    FirstName = string.IsNullOrWhiteSpace(profile.FirstName) ? "Candidato" : profile.FirstName.Trim(),
                    Course = (profile.Course ?? "").Trim(),
                    Cv = cv,
                },
                Position = config.LoadPosition(start.PositionId),
                Persona = config.GetPersona(start.RecruiterId),
                Difficulty = config.GetDifficulty(start.Difficulty),
            };
        }
    }
}
