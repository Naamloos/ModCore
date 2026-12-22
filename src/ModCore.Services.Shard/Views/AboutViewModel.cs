using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ModCore.Common.Language;

namespace ModCore.Services.Shard.Views
{
    public class AboutViewModel
    {
        public string AccentColor { get; set; } = "#5865F2";
        public required string AvatarMedia { get; set; }
        public required IModCoreLocalizer Localizer { get; set; }

        /// <summary>
        /// The previous contributors, already formatted as a list of Markdown links.
        /// </summary>
        public required string Contributors { get; set; }
    }
}
