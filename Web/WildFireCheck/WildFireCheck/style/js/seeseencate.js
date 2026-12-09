
function refreshGridView() {
    __doPostBack('<%= Timer1.UniqueID %>', '');
}

setInterval(refreshGridView, 120000); // 15 minutes in milliseconds



function onClick(element) {
    document.getElementById("img01").src = element.src;
    document.getElementById("noteTitle").innerHTML = element.alt;
    document.getElementById("modal01").style.display = "block";
    document.getElementById("viewimg").style.display = "block";
    document.getElementById("searchmenu").style.display = "none";
    document.getElementById("ListViewAddrCatalog_itemPlaceholderContainer").style.padding = "2rem .5rem";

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
        error: function (response) {
            alert("Error occurred while fetching data.");
        }
    });

    return true;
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
        dataRow.append('<img src="/icon/user.png" alt="user" style="max-width: 16px;width:100%;">');
        dataRow.append('<span>' + item.userid + ' </span>  ' + item.commend);
        dataRow.append('<span class="time-rightuser">' + item.datetime + ', at ' + item.zipcode + '</span>');
        newGridView.append(dataRow);
    });

    // Append the new GridView
    gridView.append(newGridView);
}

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


function onClickShow(element) {
    document.getElementById("viewimg").style.display = "none";
    document.getElementById("searchmenu").style.display = "block";
    document.getElementById("ListViewAddrCatalog_itemPlaceholderContainer").style.padding = "5rem .5rem";
}


function onClickShowCommend(element) {
    document.getElementById("newpostcommend").style.display = "block";
    document.getElementById("FileUpload1").style.display = "none";
    document.getElementById("bttpost").style.visibility = "hidden";
    document.getElementById("bttpost").style.display = "none";

    document.getElementById("subcommend").style.visibility = "visible";
    document.getElementById("subcommend").style.display = "block";

    document.getElementById("txtprivateto").style.display = "none";



    var condition = document.getElementById("img01").src; // Set your WHERE condition here

    // Call the server-side method using AJAX
    $.ajax({
        type: "POST",
        url: "default.aspx/GetData",
        data: JSON.stringify({ condition: condition }),
        contentType: "application/json; charset=utf-8",
        dataType: "json",
        success: function (response) {
            // Update the GridView with the retrieved data
            var data = response.d;
            $('#<%= gv1.ClientID %>').empty();
            $('#<%= gv1.ClientID %>').append(data);
        },
        error: function (response) {
            console.log(response);
        }
    });
}


function onClickShowCommendPrivate(element) {
    document.getElementById("newpostcommend").style.display = "block";
    document.getElementById("FileUpload1").style.display = "none";
    document.getElementById("bttpost").style.visibility = "visible";
    document.getElementById("bttpost").style.display = "block";

    document.getElementById("subcommend").style.visibility = "hidden";
    document.getElementById("subcommend").style.display = "none";
    //document.getElementById("privategv2").style.display = "block";
    document.getElementById("txtprivateto").style.display = "block";

    document.getElementById("bttpost").value = "Send";
}

function onClickShowNewPost(element) {
    document.getElementById("newpostcommend").style.display = "block";
    document.getElementById("FileUpload1").style.display = "block";

    document.getElementById("bttpost").style.visibility = "visible";
    document.getElementById("bttpost").style.display = "block";
    document.getElementById("bttpost").value = "Create";

    document.getElementById("subcommend").style.visibility = "hidden";
    document.getElementById("subcommend").style.display = "none";
    document.getElementById("txtprivateto").style.display = "none";
}

const everyY = new Date();
document.getElementById("everyyear").innerHTML = everyY.getFullYear();
document.getElementById("yourarea").innerHTML = "Your area: " + document.getElementById("searchword").innerHTML


$(document).ready(function () {
});



function handleAnotherSubmit() {
    var imageUrl = document.getElementById("img01").src;
    var commends = $('#txtcommend').val();
    var ip = document.getElementById("myipuser").innerHTML;
    var zipcode = document.getElementById("searchword").innerHTML;
    var userid = ip.replace(".", "");

    // Send an AJAX request to the server
    $.ajax({
        url: 'default.aspx/AddData', // Replace with the actual URL of your server-side script
        type: 'POST',
        contentType: 'application/json',
        data: JSON.stringify({ imageUrl: imageUrl, commends: commends, ip: ip, zipcode: zipcode, userid: userid }),
        success: function (response) {
            //alert('Data added successfully!');
        },
        error: function (xhr, status, error) {
            //alert('Error adding data.');
        }
    });
}