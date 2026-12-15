using System;
using System.Linq;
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
            if (!string.IsNullOrEmpty(start.StudentProfileId))
                throw new HarnessException("Invia student_profile oppure student_profile_id, non entrambi.");
            return FromProfile(config, start, new StudentProfile
            {
                FirstName = start.StudentProfile.FirstName,
                Course = start.StudentProfile.Course,
                Cv = start.StudentProfile.Cv,
            });
        }

        /// <summary>
        /// True se il "nome" inserito sembra un percorso o un file (es. il CV incollato alla domanda sbagliata):
        /// contiene \ o /, ha i due punti dopo una lettera (C:) o finisce in .txt, .md o .pdf.
        /// </summary>
        public static bool LooksLikePath(string? name)
        {
            string value = (name ?? "").Trim().Trim('"', '\'');
            if (value.Length == 0) return false;
            if (value.IndexOf('\\') >= 0 || value.IndexOf('/') >= 0) return true;
            for (int i = 1; i < value.Length; i++)
                if (value[i] == ':' && char.IsLetter(value[i - 1])) return true;
            return new[] { ".txt", ".md", ".pdf" }.Any(ext => value.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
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
