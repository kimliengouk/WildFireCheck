    function onClick(element) {

        //var hyperLink = element.parentNode.querySelector('.useridenty');

        // Retrieve the NavigateUrl attribute from the HyperLink
        //var navigateUrl = hyperLink.href;

        //document.getElementById("txtprivateto").value = navigateUrl.replace("https://localhost:44337/","");

    document.getElementById("img01").src = element.src;
    document.getElementById("noteTitle").innerHTML = element.alt;
    document.getElementById("modal01").style.display = "block";
    document.getElementById("closeview").style.display = "block";
    document.getElementById("viewimg").style.display = "block";
    document.getElementById("viewimg").style.position = "sticky";
    document.getElementById("searchmenu").style.display = "none";
    //document.getElementById("privategv2").style.display = "none";
    document.getElementById("whyjoinus").style.display = "none";
    document.getElementById("txtNoSmsThenAds").style.display = "none";

    document.getElementById("ListViewAddrCatalog_itemPlaceholderContainer").style.padding = "2rem .5rem";

    fetchData();
    //overflow();
    return true;
            }


    function fetchData() {
                var condition = document.getElementById("img01").src;

    $.ajax({
        type: "POST",
    url: "default.aspx/GetGridViewData",
    data: '{condition: "' + condition + '"}',
    contentType: "application/json; charset=utf-8",
    dataType: "json",
    success: function (response) {
                        var jsonData = JSON.parse(response.d);
    // Update the GridView with the retrieved data
    updateGridView(jsonData);

                        //document.getElementById("Label2").innerHTML = condition;
                    },
                    //error: function (response) {
        //alert("Error occurred while fetching data.");
        //}
    });
            }

    function updateGridView(data) {
                var gridView = $('#<%= gv1.ClientID %>');

    // Clear previous data
    gridView.empty();

    // Create a new GridView
    var newGridView = $('<div></div>');
    newGridView.addClass('gridview');

    // Add data rows
    $.each(data, function (index, item) {
                    var dataRow = $('<div class="containeruser"></div>');
    var imageSrc = item.image_url; // Assuming item.image_url contains the image URL
    dataRow.append('<a style="color: black;padding: 0 1rem;padding-right: 0;" title="My list" href="/see?user=' + item.userid + '"><img src="' + imageSrc + '" alt="user" style="padding-top: .15rem;max-width: 16px;width:100%;margin: 0;"></a>');
        dataRow.append('<a style="color: black;padding: 0 1rem;" title="My list" href="/see?user=' + item.userid + '"><span>' + item.userid + ' </span></a>  <span class="usercommend">' + item.commend + '</span>');
        dataRow.append('<span class="time-rightuser">' + item.datetime + ' ' + item.zipcode + '</span>');
        newGridView.append(dataRow);
                });

        // Append the new GridView
        gridView.append(newGridView);
            }

        // Make an AJAX request to retrieve data and update the GridView
        $.ajax({
            url: '/YourController/GetGridViewData', // Replace with the actual URL and controller method
        data: {condition: 'your_condition_value' }, // Replace with the condition you want to pass
        type: 'GET',
        dataType: 'json',
        success: function (data) {
            updateGridView(data);
                },
        error: function (error) {
            console.error(error);
                }
            });







        function overflow() {
                // Get the reference to the GridView control
                var gridView = document.getElementById('<%= gv1.ClientID %>');

        // Get all the rows in the GridView
        var rows = gridView.getElementsByTagName('div');

        // Variable to keep track of whether the class "containeruser" is found
        var isContainerUserFound = false;

        // Iterate through each row (start from 1 to skip the header row)
        for (var i = 1; i < rows.length; i++) {
                    var row = rows[i];

        // Check if the row has the desired class
        if (row.classList.contains('containeruser')) {
            // Set the flag to true since the class is found
            isContainerUserFound = true;
        break;
                    }
                }


        // Check if the class "containeruser" is found
        if (isContainerUserFound) {
            // Set the overflow property of the GridView table
            gridView.style.overflowY = 'scroll';
                }
        else {
            gridView.style.overflowY = 'hidden';
                }
            }
 