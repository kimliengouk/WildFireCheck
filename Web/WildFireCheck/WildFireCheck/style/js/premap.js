/*<script>*/
var map;
var markers = [];

function initializeMap() {
    var mapOptions = {
        zoom: 5,
        center: { lat: 40.712776, lng: -95.005974 } // Set the initial center of the map
    };


    map = new google.maps.Map(document.getElementById('map'), mapOptions);

    // Call the calculateDistance function after loading the map
    calculateDistance();

    // Add markers for each address on the map
    addresses.forEach(function (address) {
        var marker = new google.maps.Marker({
            position: { lat: address.latitude, lng: address.longitude },
            map: map,
            title: address.address
        });

        markers.push(marker); // Add marker to the markers array

        // Add a click event listener to the marker
        marker.addListener('click', function () {
            geocodeAddress(address.address);
        });
    });

    // Highlight marker on mouseover
    //var distanceList = document.getElementById('distanceList');

    //distanceList.addEventListener('mouseover', function (event) {
    //var target = event.target.closest('li.gotoyouraddress');
    //if (target) {
    // var index = Array.prototype.indexOf.call(distanceList.children, target);
    //highlightMarker(index);
    //}
    //});

    // Unhighlight marker on mouseout
    //distanceList.addEventListener('mouseout', function (event) {
    //var target = event.target.closest('li.gotoyouraddress');
    //if (target) {
    //var index = Array.prototype.indexOf.call(distanceList.children, target);
    //unhighlightMarker(index);
    //}
    //});


    // Highlight marker on mouseover
    var distanceList = document.getElementById('distanceList');

    function handleHighlightMove(event) {
        var target = event.target.closest('li.gotoyouraddress');
        if (target) {
            var index = Array.prototype.indexOf.call(distanceList.children, target);
            highlightMarker(index);
        }
    }
    // Unhighlight marker on mouseout
    function handleUnhighlightMove(event) {
        var target = event.target.closest('li.gotoyouraddress');
        if (target) {
            var index = Array.prototype.indexOf.call(distanceList.children, target);
            unhighlightMarker(index);
        }
    }


    distanceList.addEventListener('mouseover', handleHighlightMove);
    distanceList.addEventListener('click',handleHighlightMove);

    distanceList.addEventListener('click', handleUnhighlightMove);
    distanceList.addEventListener('click', handleUnhighlightMove);


    //distanceList.addEventListener('mouseover', handleHighlightMove);
    //distanceList.addEventListener('touchstart', handleHighlightMove);

    //distanceList.addEventListener('mouseout', handleUnhighlightMove);
    //distanceList.addEventListener('touchend', handleUnhighlightMove);

    var selectedElement = null;

    function handleHighlight(event) {
        var target = event.target.closest('li.gotoyouraddress');
        if (target) {
            var index = Array.prototype.indexOf.call(distanceList.children, target);
            highlightMarker(index);

            if (selectedElement) {
                selectedElement.classList.remove('selected'); // Remove the 'selected' class from the previously selected item
            }

            // Add the 'selected' class to indicate the selected state
            target.classList.add('selected');

            selectedElement = target; // Update the selectedElement
        }
    }

    function handleClick(event) {
        var target = event.target.closest('li.gotoyouraddress');
        if (target) {
            // Toggle the 'selected' class for the clicked item
            target.classList.toggle('selected');
        }
    }


    function handleUnhighlight(event) {
        var target = event.target.closest('li.gotoyouraddress');
        if (target && target !== selectedElement) {
            var index = Array.prototype.indexOf.call(distanceList.children, target);
            unhighlightMarker(index);

            // Remove the 'selected' class only if the target is not the currently selected element
            target.classList.remove('selected');
        }
    }

    distanceList.addEventListener('click', handleHighlight);



}

function calculateDistance() {
    if (navigator.geolocation) {
        navigator.geolocation.getCurrentPosition(function (position) {
            var myLocation = {
                lat: position.coords.latitude,
                lng: position.coords.longitude
            };

            var distanceList = document.getElementById('distanceList');
            distanceList.innerHTML = ''; // Clear previous list

            addresses.forEach(function (address) {
                var listItem = document.createElement('li');

                // Set the default placeholder image tag
                listItem.innerHTML = '<div class="imgprofile"><img class="streetViewImage" style="max-width: 365px; width: 100%;margin-right:0rem;" src="/icon/user.png" alt="user address"><a title="user id" target="_blank" style="background:none;text-decoration:none;color:#2d2d2d;font-weight:bold;" class="useriden" href="/view?user=' + address.userid + '"><img class="catuserpro" style="padding: .1rem; border: 1px solid gray; width: 30px; border-radius: 100%; height: 30px;" src=' + address.imagePRO + ' alt="userpro"><div class="userid">' +
                    address.userid + '</div></a></div><div class="useradd">' + address.address + '</div><div class="userpostabout">' + address.about +
                    '</div>' +
                    '<div><a title="My list" style="width:100%; padding:5px 10px;" class="gotomylist" href="/view?location=' + address.myhouseid + '" target="_blank">Join</a> <a href="https://www.relatedview.com/" title ="Create list" style="display:none;width:100%; padding:5px 10px;" class="gotomylist">Create</a></div>';
                listItem.classList.add('gotoyouraddress');

                distanceList.appendChild(listItem);



                var streetViewUrl = 'https://maps.googleapis.com/maps/api/streetview?' +
                    'size=300x150' + // Set the size of the street view image
                    '&location=' + encodeURIComponent(address.address) +
                    '&key=AIzaSyC0fkMdUjbPILDXAWVKSG5QM9z4zPtJ-XQ'; // Replace with your actual Google Maps API key

                // Fetch the image from the URL and replace the placeholder image
                var imageElement = listItem.querySelector('.streetViewImage');

                if (address.pictStrretAdd == "NULL" || address.pictStrretAdd == null) {
                    imageElement.src = streetViewUrl;
                } else {
                    imageElement.src = address.pictStrretAdd;
                }


            });

            // Update the labels with latitude and longitude
            var latitudeLabel = document.getElementById('<%= txtlatitude.ClientID %>');
            var longitudeLabel = document.getElementById('<%= txtlongitude.ClientID %>');

            if (latitudeLabel && longitudeLabel) {
                latitudeLabel.innerText = position.coords.latitude.toFixed(6);
                longitudeLabel.innerText = position.coords.longitude.toFixed(6);
            }
        }, function (error) {
            alert('Error getting current location: ' + error.message);
        });
    } else {
        alert('Geolocation is not supported by this browser.');
    }
}

function geocodeAddress(address) {
    var geocoder = new google.maps.Geocoder();

    // Call the geocode method to get the coordinates for the address
    geocoder.geocode({ 'address': address }, function (results, status) {
        if (status === 'OK') {
            if (results[0]) {
                var location = results[0].geometry.location;
                var latLng = { lat: location.lat(), lng: location.lng() };
                var mapsURL = 'https://www.google.com/maps/search/?api=1&query=' + encodeURIComponent(address);
                window.open(mapsURL, '_blank');
            }
        } else {
            alert('Geocode was not successful for the following reason: ' + status);
        }
    });
}







function highlightMarker(index) {
    unhighlightAllMarkers();
    var marker = markers[index];
    marker.setIcon({
        url: 'http://maps.google.com/mapfiles/ms/icons/blue-dot.png',
        scaledSize: new google.maps.Size(60, 60)
    });
    map.panTo(marker.getPosition());
}

function unhighlightMarker(index) {
    var marker = markers[index];
    marker.setIcon(null);
}

function unhighlightAllMarkers() {
    markers.forEach(function (marker) {
        marker.setIcon(null);
    });
}

function redirectToGoogleMaps(address) {
    var mapsURL = 'https://www.google.com/maps/search/?api=1&query=' + encodeURIComponent(address);
    window.open(mapsURL, '_blank');
}

// Call the initializeMap function when the page loads
google.maps.event.addDomListener(window, 'load', initializeMap);

/*</script>
 * 
 * <script>*/
        // Get the modal
        var modal = document.getElementById("myModalPost");

        // Get the button that opens the modal
        var btn = document.getElementById("myBtnPost");

        // Get the <span> element that closes the modal
        var span = document.getElementsByClassName("close-post")[0];

        // When the user clicks the button, open the modal 
        btn.onclick = function () {
            modal.style.display = "block";
        }

        // When the user clicks on <span> (x), close the modal
        span.onclick = function () {
            modal.style.display = "none";
        }

        // When the user clicks anywhere outside of the modal, close it
        window.onclick = function (event) {
            if (event.target == modal) {
                modal.style.display = "none";
            }
        }
    /*</script>
    
    <script>*/
        function myAddressList() {
            //var xx = document.getElementById("mymap");
            var x = document.getElementById("listAddressAbout");

            var y = document.getElementById("myBtnShowList");
            if (x.style.display === "none") {
                x.style.display = "block";
                //xx.style.display = "none";
                y.innerHTML = "Hide List";
            } else {
                x.style.display = "none";
                //xx.style.display = "block";
                y.innerHTML = "Show List";

            }
        }
    /*</script>


    <script>*/
        function getLocation() {
            if (navigator.geolocation) {
                navigator.geolocation.getCurrentPosition(success, error);
            } else {
                alert("Geolocation is not supported by this browser.");
            }
        }

        function success(position) {
            var latitude = position.coords.latitude;
            var longitude = position.coords.longitude;

            document.getElementById('<%= latitudeHiddenField.ClientID %>').value = latitude;
        document.getElementById('<%= longitudeHiddenField.ClientID %>').value = longitude;

            // Submit the form to the server
            document.forms[0].submit();
        }

        function error(error) {
            switch (error.code) {
                case error.PERMISSION_DENIED:
                    alert("User denied the request for Geolocation.");
                    break;
                case error.POSITION_UNAVAILABLE:
                    alert("Location information is unavailable.");
                    break;
                case error.TIMEOUT:
                    alert("The request to get user location timed out.");
                    break;
                case error.UNKNOWN_ERROR:
                    alert("An unknown error occurred.");
                    break;
            }
        }
   /* </script>*/