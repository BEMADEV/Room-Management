// <copyright>
// Copyright by BEMA Software Services
//
// Licensed under the Rock Community License (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.rockrms.com/license
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
// </copyright>
//
namespace com.bemaservices.RoomManagement.SystemGuid
{
    /// <summary>
    /// Entity Types
    /// </summary>
    public static class EntityType
    {
        /// <summary>
        /// The reservation
        /// </summary>
        public const string RESERVATION = "839768A3-10D6-446C-A65B-B8F9EFD7808F";

        /// <summary>
        /// The reservation approval group
        /// </summary>
        public const string RESERVATION_APPROVAL_GROUP = "BCB613C8-D7FF-4527-936B-6F20C04DB5F0";

        /// <summary>
        /// The reservation door lock schedule
        /// </summary>
        public const string RESERVATION_DOOR_LOCK_SCHEDULE = "8AE76BCE-CFD1-4644-B004-389D2A39D4E0";

        /// <summary>
        /// The reservation linkage
        /// </summary>
        public const string RESERVATION_LINKAGE = "EE1FC027-5CB8-4AD7-8F42-01D35FAE5D95";

        /// <summary>
        /// The reservation location
        /// </summary>
        public const string RESERVATION_LOCATION = "07084E96-2907-4741-80DF-016AB5981D12";

        /// <summary>
        /// The reservation question. Migration 013 registered this Guid; migration 050 reconciles the entity type row so
        /// the model can declare it.
        /// </summary>
        public const string RESERVATION_QUESTION = "F42FB8A5-D646-4FA8-AABE-D47B53A9CE35";

        /// <summary>
        /// The reservation resource
        /// </summary>
        public const string RESERVATION_RESOURCE = "A9A1F735-0298-4137-BCC1-A9117B6543C9";

        /// <summary>
        /// The resource
        /// </summary>
        public const string RESOURCE = "35584736-8FE2-48DA-9121-3AFD07A2DA8D";
       
    }
}