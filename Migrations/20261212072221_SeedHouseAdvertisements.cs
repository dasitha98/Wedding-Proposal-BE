using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wedding_Proposal_BE.Migrations
{
    /// <summary>
    /// The first two left-menu ads: house ads for the site's own features, so the space isn't
    /// empty before paying advertisers arrive. Super admins can edit or delete them on the
    /// Advertisements page; the images are served by the web app from /public/ads.
    /// </summary>
    public partial class SeedHouseAdvertisements : Migration
    {
        private static readonly Guid GoGoldId = new("6f1d3c2a-8b4e-4a57-9c1e-2d7b5a9e0c11");
        private static readonly Guid AddPhotosId = new("a3e9b7d4-1c6f-4f28-8e5a-7b0c2d4f6e22");

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var now = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
            migrationBuilder.InsertData(
                table: "Advertisements",
                columns: new[] { "Id", "Advertiser", "Headline", "ImageUrl", "LinkUrl", "CtaLabel", "DisplayOrder", "IsActive", "StartsOn", "EndsOn", "CreatedAt", "UpdatedAt" },
                values: new object[,]
                {
                    { GoGoldId, "Wedding Proposal Gold", "Reply to requests and message your matches", "https://manaliya.lk/ads/go-gold.png", "https://manaliya.lk/", "Go Gold", 1, true, null, null, now, now },
                    { AddPhotosId, "Wedding Proposal", "Add photos to your profile and stand out", "https://manaliya.lk/ads/add-photos.png", "https://manaliya.lk/profile/edit", "Add photos", 2, true, null, null, now, now },
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(table: "Advertisements", keyColumn: "Id", keyValue: GoGoldId);
            migrationBuilder.DeleteData(table: "Advertisements", keyColumn: "Id", keyValue: AddPhotosId);
        }
    }
}
